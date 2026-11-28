using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Mosaic.App.Hosting;
using Mosaic.Core.Browser;
using Mosaic.Core.Productivity;
using Windows.System;

namespace Mosaic.App.Features.Productivity;

/// <summary>Runs once the window and engines exist (<see cref="FeatureMounts.Startup"/>).</summary>
internal static class ProductivityStartup
{
    public const string FullScreen = "View/Full Screen";

    /// <summary>How the window's shortcuts are dispatched, for <c>dump</c>: "keyHandler" or "accelerators".</summary>
    public static string Dispatch { get; private set; } = "none";

    /// <summary>Other areas' accelerators the catalogue took over (key, modifiers), for <c>dump</c>.</summary>
    public static List<string> TakenOver { get; } = [];

    public static void Start(BrowserModel model, Window window)
    {
        var queue = window.DispatcherQueue;
        var shortcuts = model.Productivity.Shortcuts;
        // After the first frame: the saved settings are read on the thread pool.
        queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = model.Productivity.StartAsync());

        // F11: the window full screen (Windows convention).
        ShortcutCommands.Register(
            new ShortcutCommand(FullScreen, "Full Screen", "View", KeyCombo.Plain(KeyCombo.FunctionKey(11))),
            _ => ToggleFullScreen(window));

        var closed = false;
        window.Closed += (_, _) => closed = true;
        if (window is MainWindow main)
        {
            // The window's one entry for shortcuts: it sees every key press first, from Mosaic's
            // controls and (forwarded by WebView2) from Chromium pages.
            main.KeyHandler = (key, modifiers) => !closed && HandleKey(model, queue, new KeyCombo((int)key, modifiers));
            Dispatch = "keyHandler";
            // Areas that added their own accelerators for keys now in the catalogue: the key
            // handler runs first, and a key the user moved elsewhere must not still act.
            queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!closed) TakeOverAccelerators(main.Root, shortcuts);
            });
            void Activated(object sender, WindowActivatedEventArgs args)
            {
                if (!closed) TakeOverAccelerators(main.Root, shortcuts);
            }
            window.Activated += Activated;
            window.Closed += (_, _) =>
            {
                window.Activated -= Activated;
                main.KeyHandler = null;
            };
            EmbedSpeedDial(model, main);
        }
        else
        {
            new ShortcutAccelerators(model, window).Attach();
            Dispatch = "accelerators";
        }

        // Commands other areas register later (from any thread) reach the key handler and Gecko.
        void CatalogueChanged() => queue.TryEnqueue(() =>
        {
            if (!closed) shortcuts.Refresh();
        });
        ShortcutCommands.Changed += CatalogueChanged;
        window.Closed += (_, _) => ShortcutCommands.Changed -= CatalogueChanged;

        new CommandPaletteHost(model, window).Attach();
        ProductivityRender.Register(window);
        window.Closed += (_, _) => model.Productivity.Shutdown();  // never throws
    }

    /// <summary>
    /// True consumes the key. A bound shortcut runs (after the key event: WebView2 waits while a
    /// forwarded key is handled); one that cannot run now passes through, like a disabled menu
    /// item. A default the user moved elsewhere is swallowed. While Settings records a shortcut,
    /// every key is left to the recorder (it listens to handled keys too) and to nobody else.
    /// </summary>
    internal static bool HandleKey(BrowserModel model, Microsoft.UI.Dispatching.DispatcherQueue queue, KeyCombo combo)
    {
        var shortcuts = model.Productivity.Shortcuts;
        if (shortcuts.IsSuspended) return true;
        if (shortcuts.Match(combo) is not { } id) return shortcuts.IsReleasedDefault(combo);
        if (!shortcuts.CanPerform(id)) return false;
        queue.TryEnqueue(() => shortcuts.Perform(id));
        return true;
    }

    private static void TakeOverAccelerators(UIElement root, ShortcutManager shortcuts)
    {
        var defaults = shortcuts.Commands.SelectMany(command => command.Defaults).ToHashSet();
        try
        {
            Sweep(root, 0);
        }
        catch (Exception error) when (error is global::System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // The window is going away.
        }

        void Sweep(DependencyObject element, int depth)
        {
            if (element is UIElement ui)
            {
                foreach (var accelerator in ui.KeyboardAccelerators.ToList())
                {
                    var combo = new KeyCombo((int)accelerator.Key, ModifiersOf(accelerator.Modifiers));
                    if (!defaults.Contains(combo)) continue;
                    ui.KeyboardAccelerators.Remove(accelerator);
                    TakenOver.Add($"{combo.DisplayString} on {ui.GetType().Name}");
                }
            }
            // The window root and the shell's own root hold them; menus keep theirs.
            if (depth >= 3) return;
            var count = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < count; i++) Sweep(VisualTreeHelper.GetChild(element, i), depth + 1);
        }
    }

    private static ShortcutModifiers ModifiersOf(VirtualKeyModifiers modifiers)
    {
        var result = ShortcutModifiers.None;
        if (modifiers.HasFlag(VirtualKeyModifiers.Control)) result |= ShortcutModifiers.Control;
        if (modifiers.HasFlag(VirtualKeyModifiers.Shift)) result |= ShortcutModifiers.Shift;
        if (modifiers.HasFlag(VirtualKeyModifiers.Menu)) result |= ShortcutModifiers.Alt;
        return result;
    }

    /// <summary>
    /// Speed Dial under the search field of the winui area's start page (what a blank tab shows),
    /// where its remarks say it goes. The page's third row is empty space below the field.
    /// </summary>
    private static void EmbedSpeedDial(BrowserModel model, MainWindow main)
    {
        var startPage = main.ContentArea.Children.OfType<StartPage>().FirstOrDefault();
        if (startPage is null || startPage.RowDefinitions.Count < 3) return;
        // The configured New Tab background goes under everything on the page.
        var backdrop = new NewTabBackdrop(model);
        Grid.SetRowSpan(backdrop, startPage.RowDefinitions.Count);
        startPage.Children.Insert(0, backdrop);
        SpeedDialView.EmbeddedBackdrop = backdrop;
        var dial = new SpeedDialView(model, embedded: true) { Margin = new Thickness(0, 28, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        Grid.SetRow(dial, 2);
        startPage.Children.Add(dial);
        SpeedDialView.Embedded = dial;
    }

    private static void ToggleFullScreen(Window window)
    {
        var appWindow = window.AppWindow;
        appWindow.SetPresenter(appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen
            ? AppWindowPresenterKind.Default
            : AppWindowPresenterKind.FullScreen);
    }
}
