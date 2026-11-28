using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mosaic.Core.Browser;
using Mosaic.Core.Privacy;
using Mosaic.Core.Shell;
using Mosaic.Core.Tabs;
using Mosaic.App.Features.Tabs;

namespace Mosaic.App.Features.Shell;

/// <summary>How a tab is drawn.</summary>
internal enum TabLook
{
    /// <summary>Chrome: shaped, the selected one merges into the toolbar below.</summary>
    Shaped,
    /// <summary>Opera and Edge: separate rounded tabs.</summary>
    Rounded,
    /// <summary>Equal segments filling the bar.</summary>
    Segmented,
    /// <summary>A row in the vertical tab list.</summary>
    Row,
    /// <summary>Just the icon (Edge's collapsed tab pane).</summary>
    Icon,
}

/// <summary>
/// One tab: its icon (the site's initial with the engine's dot, or a spinner while loading),
/// title and close button. The tab and its close button are separate controls so both are
/// reachable with the keyboard and named for Narrator. Middle-click closes; right-click opens
/// the tab menu.
/// </summary>
internal sealed class TabItemView : Grid
{
    private readonly ShellRoot shell;
    private readonly TabLook look;
    private readonly Border background = new();
    private readonly Button main;
    private readonly Button? close;
    private readonly TextBlock title;
    private readonly Border tile;
    private readonly TextBlock initial;
    private readonly Ellipse dot;
    private readonly Grid spinnerHost;
    private ProgressRing? spinner;
    private readonly Border stripe;
    private readonly FontIcon muted;
    private bool hovering;

    public BrowserTab Tab { get; }

    public TabLook Look => look;

    public TabItemView(ShellRoot shell, BrowserTab tab, TabLook look)
    {
        this.shell = shell;
        this.look = look;
        Tab = tab;
        var theme = shell.Theme;
        var m = theme.Metrics;
        var r = theme.CornerRadius;
        background.CornerRadius = look switch
        {
            TabLook.Shaped => new CornerRadius(Math.Max(r, 6), Math.Max(r, 6), 0, 0),
            TabLook.Row => new CornerRadius(Math.Max(r, 6)),
            _ => new CornerRadius(r),
        };
        Children.Add(background);

        initial = ShellUi.Text("", 10 * m.Scale, theme.AccentText, semibold: true);
        initial.HorizontalAlignment = HorizontalAlignment.Center;
        initial.TextTrimming = TextTrimming.None;
        tile = new Border
        {
            Width = 16 * m.Scale,
            Height = 16 * m.Scale,
            CornerRadius = new CornerRadius(4),
            Background = theme.AccentSubtle,
            Child = initial,
        };
        dot = new Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2) };
        spinnerHost = new Grid();
        var iconHost = new Grid { Width = 18 * m.Scale, Height = 18 * m.Scale, VerticalAlignment = VerticalAlignment.Center };
        iconHost.Children.Add(tile);
        iconHost.Children.Add(dot);
        iconHost.Children.Add(spinnerHost);
        AutomationProperties.SetAccessibilityView(iconHost, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);

        title = ShellUi.Text("", m.Font - (look == TabLook.Row ? 0 : 0.5));
        muted = ShellUi.Icon("speaker.slash", 11 * m.Scale, theme.SecondaryText);
        muted.Visibility = Visibility.Collapsed;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(iconHost);
        if (look != TabLook.Icon)
        {
            content.Children.Add(muted);
            content.Children.Add(title);
        }

        main = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = look is TabLook.Icon or TabLook.Segmented ? HorizontalAlignment.Center : HorizontalAlignment.Left,
        }.Subtle(theme, background.CornerRadius.TopLeft);
        // The tab draws its own hover and selection.
        main.Resources["ButtonBackgroundPointerOver"] = theme.Transparent;
        main.Resources["ButtonBackgroundPressed"] = theme.Transparent;
        main.Padding = new Thickness(look == TabLook.Icon ? 0 : 10, 0, look == TabLook.Icon ? 0 : 30, 0);
        main.Click += (_, _) => shell.Model.Select(tab);
        Children.Add(main);

        if (look != TabLook.Icon)
        {
            close = new Button
            {
                Content = ShellUi.Icon("xmark", 10 * m.Scale),
                Width = 22 * m.Scale,
                Height = 22 * m.Scale,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            }.Subtle(theme, 5);
            close.Click += (_, _) => shell.Model.Close(tab);
            Children.Add(close);
        }

        PointerEntered += (_, _) => { hovering = true; Refresh(); };
        PointerExited += (_, _) => { hovering = false; Refresh(); };
        PointerPressed += OnPointerPressed;
        // The tabs area's tab menu (pin, mute, duplicate, groups, workspaces, close…) and its
        // drag-and-drop rules.
        main.ContextRequested += (_, e) =>
        {
            // The tabs area's menu, built the first time it is asked for.
            main.ContextFlyout ??= TabsMenus.ForTab(shell.Model, tab);
            if (e.TryGetPosition(main, out var point)) main.ContextFlyout.ShowAt(main, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
            else main.ContextFlyout.ShowAt(main);
            e.Handled = true;
        };
        CanDrag = true;
        AllowDrop = true;
        DragStarting += (_, e) => TabDragDrop.Start(e, tab);
        DragOver += (_, e) => TabDragDrop.AcceptMove(e);
        Drop += async (_, e) => await TabDragDrop.DropOn(shell.Model, e, tab, this, vertical: look == TabLook.Row);
        stripe = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 8, 1), CornerRadius = new CornerRadius(1), Visibility = Visibility.Collapsed };
        Children.Add(stripe);

        PropertyChangedEventHandler handler = (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            tab.PropertyChanged += handler;
            theme.SystemSettingsChanged += Refresh;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            tab.PropertyChanged -= handler;
            theme.SystemSettingsChanged -= Refresh;
            if (spinner is not null) spinner.IsActive = false;
        };
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            e.Handled = true;
            shell.Model.Close(Tab);
        }
    }

    public void Refresh()
    {
        var theme = shell.Theme;
        var tab = Tab;
        var selected = tab.IsSelected;
        title.Text = tab.DisplayTitle;
        title.Foreground = selected ? theme.PrimaryText : theme.SecondaryText;
        title.FontWeight = selected && look == TabLook.Row ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        var first = tab.DisplayTitle.FirstOrDefault(char.IsLetterOrDigit);
        initial.Text = tab.IsStartPage ? "+" : first != default ? char.ToUpperInvariant(first).ToString() : "\u2022";
        dot.Fill = new SolidColorBrush(ShellTheme.EngineTint(tab.Engine));
        // Private tabs (privacy area) wear the private badge.
        var isPrivate = tab.IsPrivate;
        if (isPrivate)
        {
            initial.Text = "";
            tile.Child = ShellUi.Icon("private", 11 * shell.Theme.Metrics.Scale, new SolidColorBrush(Microsoft.UI.Colors.White));
            tile.Background = new SolidColorBrush(ShellTheme.C(0x5B, 0x3F, 0xB5));
        }
        else if (tile.Child is not TextBlock)
        {
            tile.Child = initial;
            tile.Background = shell.Theme.AccentSubtle;
        }
        if (tab.IsLoading && spinner is null) spinnerHost.Children.Add(spinner = new ProgressRing { Width = 14, Height = 14 });
        if (spinner is not null)
        {
            spinner.IsActive = tab.IsLoading;
            spinner.Visibility = tab.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        }
        tile.Visibility = tab.IsLoading ? Visibility.Collapsed : Visibility.Visible;
        background.Background = selected
            ? (look == TabLook.Shaped && theme.Layout.Appearance.ToolbarSurface ? theme.Surface : look == TabLook.Row ? theme.SidebarSelection : theme.SelectedTab)
            : hovering ? theme.Hover : theme.Transparent;
        if (look == TabLook.Shaped && selected && !theme.Layout.Appearance.ToolbarSurface) background.Background = theme.SelectedTab;
        if (close is not null)
        {
            close.Visibility = selected || hovering || theme.AlwaysShowTabCloseButtons || look == TabLook.Row && hovering
                ? Visibility.Visible : Visibility.Collapsed;
            if (ActualWidth > 0 && ActualWidth < 76 && !selected) close.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(close, $"Close {tab.DisplayTitle}");
            ToolTipService.SetToolTip(close, "Close tab (Ctrl+W)");
        }
        muted.Visibility = tab.IsMuted ? Visibility.Visible : Visibility.Collapsed;
        if (shell.Model.GroupOf(tab) is { } group && !tab.IsPinned)
        {
            var (r, g, b) = group.Color.Rgb();
            stripe.Background = new SolidColorBrush(ShellTheme.C(r, g, b));
            stripe.Visibility = Visibility.Visible;
            if (look == TabLook.Row) stripe.Width = 3;
        }
        else
        {
            stripe.Visibility = Visibility.Collapsed;
        }
        var state = string.Join(", ", new[] { isPrivate ? "private" : null, tab.IsPinned ? "pinned" : null, tab.IsMuted ? "muted" : null }.Where(x => x is not null));
        AutomationProperties.SetName(main, state.Length > 0 ? $"{tab.AccessibleName}, {state}" : tab.AccessibleName);
        AutomationProperties.SetItemStatus(main, selected ? "Selected" : "");
        ToolTipService.SetToolTip(main, $"{tab.DisplayTitle}\n{tab.EngineHint}");
    }
}

/// <summary>A group's header in a strip: its colour and name; click folds it, right-click is the tabs area's group menu.</summary>
internal sealed class GroupHeaderView : Button
{
    public GroupHeaderView(ShellRoot shell, TabGroup group, bool vertical)
    {
        var theme = shell.Theme;
        var (r, g, b) = group.Color.Rgb();
        var color = ShellTheme.C(r, g, b);
        var dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(dot);
        content.Children.Add(ShellUi.Text(group.Name.Length > 0 ? group.Name : "Group", theme.Metrics.SmallFont, theme.PrimaryText, semibold: true));
        if (vertical) content.Children.Add(ShellUi.Icon(group.IsCollapsed ? "chevron.right" : "chevron.down", 10, theme.SecondaryText));
        Content = content;
        this.Subtle(theme, Math.Max(6, theme.CornerRadius));
        Background = new SolidColorBrush(ShellTheme.WithAlpha(color, 0.18));
        Padding = new Thickness(10, 0, 10, 0);
        HorizontalAlignment = vertical ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        HorizontalContentAlignment = HorizontalAlignment.Left;
        Click += (_, _) => shell.Model.ToggleGroupCollapsed(group.Id);
        ContextRequested += (_, e) =>
        {
            ContextFlyout ??= TabsMenus.ForGroup(shell.Model, group);
            ContextFlyout.ShowAt(this);
            e.Handled = true;
        };
        CanDrag = true;
        DragStarting += (_, e) => TabDragDrop.StartGroup(e, group.Id);
        var name = $"Group {group.Name}, {group.Color.DisplayName()}, {(group.IsCollapsed ? "collapsed" : "expanded")}";
        this.Named(name, group.IsCollapsed ? "Expand the group" : "Collapse the group");
    }
}

/// <summary>Builds a strip's items from the tabs area's <c>TabStrip()</c> and rebuilds when tabs or their organisation change.</summary>
internal abstract class TabCollectionView : Grid
{
    protected readonly ShellRoot shell;
    private readonly Dictionary<BrowserTab, TabItemView> views = [];
    private bool scheduled;

    protected TabCollectionView(ShellRoot shell)
    {
        this.shell = shell;
        NotifyCollectionChangedEventHandler changed = (_, _) => Schedule();
        Action organised = Schedule;
        Loaded += (_, _) =>
        {
            shell.Model.VisibleTabs.CollectionChanged += changed;
            shell.Model.TabOrganizationChanged += organised;
            Rebuild();
        };
        Unloaded += (_, _) =>
        {
            shell.Model.VisibleTabs.CollectionChanged -= changed;
            shell.Model.TabOrganizationChanged -= organised;
        };
    }

    private void Schedule()
    {
        if (scheduled) return;
        scheduled = true;
        ShellUi.Later(DispatcherQueue, () =>
        {
            scheduled = false;
            Rebuild();
        });
    }

    protected TabItemView View(BrowserTab tab, TabLook look)
    {
        if (!views.TryGetValue(tab, out var view) || view.Look != look) views[tab] = view = new TabItemView(shell, tab, look);
        return view;
    }

    protected void Forget(IEnumerable<BrowserTab> current)
    {
        foreach (var gone in views.Keys.Except(current).ToList()) views.Remove(gone);
    }

    protected abstract void Rebuild();
}

/// <summary>
/// Horizontal tabs (port of macOS's <c>HorizontalTabStrip</c>): shaped, rounded or segmented;
/// pinned tabs as icons first, group headers before their tabs, collapsed groups folded; the
/// new-tab button right after the last tab when the layout attaches it. Tabs share the width
/// between a minimum and a maximum and scroll when there are too many.
/// </summary>
internal sealed class HorizontalTabStrip : TabCollectionView
{
    private readonly TabStyle style;
    private readonly StackPanel tabs = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer scroller;
    private readonly Button? newTab;

    public HorizontalTabStrip(ShellRoot shell, TabStyle style, bool newTabAttached) : base(shell)
    {
        this.style = style;
        var m = shell.Theme.Metrics;
        tabs.Spacing = style == TabStyle.Chrome ? 0 : 4;
        scroller = new ScrollViewer
        {
            Content = tabs,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        AutomationProperties.SetName(scroller, "Tab strip");
        AutomationProperties.SetName(this, "Tabs");
        AutomationProperties.SetLandmarkType(this, AutomationLandmarkType.Navigation);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) });
        Children.Add(scroller);
        // Dropping after the last tab moves a tab to the end.
        AllowDrop = true;
        DragOver += (_, e) => TabDragDrop.AcceptMove(e);
        Drop += async (_, e) => await TabDragDrop.DropBefore(shell.Model, e, null);
        if (newTabAttached)
        {
            newTab = ShellUi.IconButton(shell.Theme, "plus", "New Tab", "Ctrl+T", shell.Model.OpenNewTabFromShell);
            newTab.Margin = new Thickness(4, 0, 0, 0);
            newTab.VerticalAlignment = VerticalAlignment.Center;
            ShellUi.LazyContextMenu(newTab, () => TabsMenus.RecentlyClosed(shell.Model));
            SetColumn(newTab, 1);
            Children.Add(newTab);
        }
        VerticalAlignment = style == TabStyle.Chrome ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        Height = style == TabStyle.Chrome ? m.TabHeight + 2 : m.TabHeight;
        SizeChanged += (_, _) => Size();
    }

    protected override void Rebuild()
    {
        var look = style switch { TabStyle.Chrome => TabLook.Shaped, TabStyle.Safari => TabLook.Segmented, _ => TabLook.Rounded };
        var entries = shell.Model.TabStrip();
        Forget(entries.Where(e => e.Tab is not null).Select(e => e.Tab!));
        tabs.Children.Clear();
        var visible = entries.Where(e => e.Kind == TabStripEntryKind.Tab && !e.IsHidden).ToList();
        var position = 0;
        foreach (var entry in entries)
        {
            if (entry.Kind == TabStripEntryKind.GroupHeader && entry.Group is { } group)
            {
                tabs.Children.Add(new GroupHeaderView(shell, group, vertical: false) { Height = Height - 6, VerticalAlignment = VerticalAlignment.Center });
                continue;
            }
            if (entry.Tab is not { } tab || entry.IsHidden) continue;
            var view = View(tab, tab.IsPinned ? TabLook.Icon : look);
            AutomationProperties.SetPositionInSet(view, ++position);
            AutomationProperties.SetSizeOfSet(view, visible.Count);
            tabs.Children.Add(view);
        }
        Size();
        shell.TitleBarChanged();
    }

    private void Size()
    {
        var all = tabs.Children.OfType<TabItemView>().ToList();
        var pinned = all.Where(v => v.Look == TabLook.Icon).ToList();
        var regular = all.Where(v => v.Look != TabLook.Icon).ToList();
        var headers = tabs.Children.OfType<GroupHeaderView>().ToList();
        var m = shell.Theme.Metrics;
        var newTabWidth = newTab is null ? 0 : newTab.Width + 4;
        var pinnedWidth = 40 * m.Scale;
        foreach (var header in headers) header.Measure(new Windows.Foundation.Size(double.PositiveInfinity, Height));
        var fixedWidth = pinned.Count * pinnedWidth + headers.Sum(h => h.DesiredSize.Width) + Math.Max(0, tabs.Children.Count - 1) * tabs.Spacing;
        var available = Math.Max(0, ActualWidth - newTabWidth - fixedWidth);
        var (min, max) = style switch
        {
            TabStyle.Chrome => (56.0, 240.0),
            TabStyle.Safari => (90.0, double.PositiveInfinity),
            _ => (64.0, 228.0),
        };
        var width = Math.Clamp(Math.Floor(available / Math.Max(1, regular.Count)), min * m.Scale, max * m.Scale);
        foreach (var view in pinned)
        {
            view.Width = pinnedWidth;
            view.Height = Height;
        }
        foreach (var view in regular)
        {
            view.Width = width;
            view.Height = Height;
        }
        scroller.MaxWidth = Math.Max(0, ActualWidth - newTabWidth);
        var needed = fixedWidth + width * regular.Count;
        ColumnDefinitions[0].Width = needed <= scroller.MaxWidth ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        foreach (var view in all) view.Refresh();
    }
}

/// <summary>
/// The sidebar's tab list (port of macOS's <c>VerticalTabList</c>): pinned tabs as a grid of
/// icons, a New Tab row, then groups and tabs as rows.
/// </summary>
internal sealed class VerticalTabList : TabCollectionView
{
    private readonly StackPanel rows = new() { Spacing = 2, Padding = new Thickness(8, 4, 8, 8) };
    private readonly Button newTab;

    public VerticalTabList(ShellRoot shell) : base(shell)
    {
        var theme = shell.Theme;
        var m = theme.Metrics;
        var rowScroller = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false };
        AutomationProperties.SetName(rowScroller, "Tab list");
        Children.Add(rowScroller);
        AutomationProperties.SetName(this, "Tabs");
        AutomationProperties.SetLandmarkType(this, AutomationLandmarkType.Navigation);
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        label.Children.Add(ShellUi.Icon("plus", m.Icon - 1, theme.SecondaryText));
        label.Children.Add(ShellUi.Text("New Tab", m.Font, theme.SecondaryText));
        newTab = new Button
        {
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = m.SidebarRowHeight,
        }.Subtle(theme, Math.Max(theme.CornerRadius, 6));
        newTab.Padding = new Thickness(11, 0, 8, 0);
        newTab.Click += (_, _) => shell.Model.OpenNewTabFromShell();
        ShellUi.LazyContextMenu(newTab, () => TabsMenus.RecentlyClosed(shell.Model));
        newTab.Named("New Tab", "New Tab (Ctrl+T)");
        AllowDrop = true;
        DragOver += (_, e) => TabDragDrop.AcceptMove(e);
        Drop += async (_, e) => await TabDragDrop.DropBefore(shell.Model, e, null);
    }

    protected override void Rebuild()
    {
        var m = shell.Theme.Metrics;
        var entries = shell.Model.TabStrip();
        Forget(entries.Where(e => e.Tab is not null).Select(e => e.Tab!));
        rows.Children.Clear();
        var pinned = entries.Where(e => e.Tab is { IsPinned: true }).Select(e => e.Tab!).ToList();
        if (pinned.Count > 0)
        {
            // Arc's pinned favourites: up to four per row.
            var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6, Margin = new Thickness(0, 2, 0, 6) };
            for (var c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < pinned.Count; i++)
            {
                if (i % 4 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var tile = View(pinned[i], TabLook.Icon);
                tile.Height = 40 * m.Scale;
                tile.Width = double.NaN;
                SetRow(tile, i / 4);
                SetColumn(tile, i % 4);
                grid.Children.Add(tile);
            }
            AutomationProperties.SetName(grid, "Pinned tabs");
            rows.Children.Add(grid);
        }
        rows.Children.Add(newTab);
        var visible = entries.Where(e => e.Tab is { IsPinned: false } && !e.IsHidden).ToList();
        var position = 0;
        foreach (var entry in entries)
        {
            if (entry.Kind == TabStripEntryKind.GroupHeader && entry.Group is { } group)
            {
                rows.Children.Add(new GroupHeaderView(shell, group, vertical: true) { Height = m.SidebarRowHeight - 4, Margin = new Thickness(0, 4, 0, 0) });
                continue;
            }
            if (entry.Tab is not { IsPinned: false } tab || entry.IsHidden) continue;
            var view = View(tab, TabLook.Row);
            view.Height = m.SidebarRowHeight;
            view.Margin = entry.Group is not null ? new Thickness(10, 0, 0, 0) : new Thickness(0);
            AutomationProperties.SetPositionInSet(view, ++position);
            AutomationProperties.SetSizeOfSet(view, visible.Count);
            rows.Children.Add(view);
        }
    }
}

/// <summary>Edge's collapsed vertical tab pane: the expand button, New Tab, and one icon per tab.</summary>
internal sealed class TabIconStrip : TabCollectionView
{
    private readonly StackPanel icons = new() { Spacing = 4, Padding = new Thickness(0, 4, 0, 8), HorizontalAlignment = HorizontalAlignment.Center };

    public TabIconStrip(ShellRoot shell) : base(shell)
    {
        var theme = shell.Theme;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        top.Children.Add(ShellUi.IconButton(theme, "sidebar.left", "Expand the tab pane", "Ctrl+Shift+L", shell.Model.ToggleSidebar));
        top.Children.Add(ShellUi.IconButton(theme, "plus", "New Tab", "Ctrl+T", shell.Model.OpenNewTabFromShell));
        Children.Add(top);
        var scroller = new ScrollViewer { Content = icons, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, IsTabStop = false };
        AutomationProperties.SetName(scroller, "Tab icons");
        SetRow(scroller, 1);
        Children.Add(scroller);
        AutomationProperties.SetName(this, "Tabs");
        AutomationProperties.SetLandmarkType(this, AutomationLandmarkType.Navigation);
    }

    protected override void Rebuild()
    {
        var m = shell.Theme.Metrics;
        var tabs = shell.Model.TabStrip().Where(e => e.Tab is not null && !e.IsHidden).Select(e => e.Tab!).ToList();
        Forget(tabs);
        icons.Children.Clear();
        foreach (var tab in tabs)
        {
            var view = View(tab, TabLook.Icon);
            view.Width = m.Button + 4;
            view.Height = m.Button + 4;
            icons.Children.Add(view);
        }
    }
}
