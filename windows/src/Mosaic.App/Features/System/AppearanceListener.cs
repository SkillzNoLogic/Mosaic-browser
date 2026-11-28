using Microsoft.UI.Dispatching;
using Mosaic.Core.WindowsIntegration;
using Windows.UI.ViewManagement;

namespace Mosaic.App.Features.System;

/// <summary>
/// Feeds <see cref="SystemAppearanceMonitor"/> from Windows: UISettings (app light/dark mode,
/// accent colours, transparency, animations, text scale) and SystemParametersInfo
/// (high contrast: AccessibilitySettings' change event is unavailable to unpackaged apps and
/// throws "Element not found"). Started on the first subscription or read, not at startup. Windows raises these
/// events on background threads; readings are taken and published on the UI thread.
/// </summary>
internal static class AppearanceListener
{
    // Kept alive for the process: the events stop when these are collected.
    private static UISettings? settings;
    private static DispatcherQueue? dispatcher;

    public static string Status { get; private set; } = "not started";

    public static void Start()
    {
        dispatcher = SystemIntegration.Dispatcher ?? DispatcherQueue.GetForCurrentThread();
        var problems = new List<string>();
        try
        {
            settings = new UISettings();
        }
        catch (Exception error)
        {
            Status = "failed: " + error.Message;
            return;
        }
        // Each subscription on its own: some are unavailable to unpackaged desktop apps.
        // ColorValuesChanged also fires when high contrast is switched on or off.
        Subscribe(() => settings.ColorValuesChanged += (_, _) => Refresh(), "ColorValuesChanged", problems);
        Subscribe(() => settings.AdvancedEffectsEnabledChanged += (_, _) => Refresh(), "AdvancedEffectsEnabledChanged", problems);
        Subscribe(() => settings.TextScaleFactorChanged += (_, _) => Refresh(), "TextScaleFactorChanged", problems);
        Status = problems.Count == 0 ? "listening" : "listening (unavailable: " + string.Join(", ", problems) + ")";
        Read();
    }

    private static void Subscribe(Action subscribe, string name, List<string> problems)
    {
        try { subscribe(); }
        catch (Exception) { problems.Add(name); }
    }

    private static void Refresh()
    {
        if (dispatcher is null || dispatcher.HasThreadAccess) Read();
        else dispatcher.TryEnqueue(Read);
    }

    private static void Read()
    {
        if (settings is null) return;
        try
        {
            static string Hex(Windows.UI.Color c) => SystemAppearance.Hex(c.R, c.G, c.B);
            var background = settings.GetColorValue(UIColorType.Background);
            var accent = new Dictionary<string, string>
            {
                ["accent"] = Hex(settings.GetColorValue(UIColorType.Accent)),
                ["light1"] = Hex(settings.GetColorValue(UIColorType.AccentLight1)),
                ["light2"] = Hex(settings.GetColorValue(UIColorType.AccentLight2)),
                ["light3"] = Hex(settings.GetColorValue(UIColorType.AccentLight3)),
                ["dark1"] = Hex(settings.GetColorValue(UIColorType.AccentDark1)),
                ["dark2"] = Hex(settings.GetColorValue(UIColorType.AccentDark2)),
                ["dark3"] = Hex(settings.GetColorValue(UIColorType.AccentDark3)),
            };
            var (highContrast, scheme) = HighContrast.Read();
            SystemAppearanceMonitor.Update(new SystemAppearance(
                Dark: background.R + background.G + background.B < 384,  // the app-mode background is black in dark mode
                HighContrast: highContrast,
                HighContrastScheme: highContrast ? scheme : null,
                Accent: accent,
                TransparencyEnabled: settings.AdvancedEffectsEnabled,
                AnimationsEnabled: settings.AnimationsEnabled,
                TextScale: settings.TextScaleFactor));
        }
        catch (Exception error)
        {
            Status = "failed: " + error.Message;
        }
    }
}

/// <summary>SPI_GETHIGHCONTRAST: whether high contrast is on, and its theme name.</summary>
internal static partial class HighContrast
{
    [global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct HIGHCONTRASTW
    {
        public uint Size;
        public uint Flags;
        public nint DefaultScheme;
    }

    private const uint SPI_GETHIGHCONTRAST = 0x0042;
    private const uint HCF_HIGHCONTRASTON = 0x1;

    [global::System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: global::System.Runtime.InteropServices.MarshalAs(global::System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, ref HIGHCONTRASTW value, uint winIni);

    public static (bool On, string? Scheme) Read()
    {
        var value = new HIGHCONTRASTW { Size = (uint)global::System.Runtime.InteropServices.Marshal.SizeOf<HIGHCONTRASTW>() };
        if (!SystemParametersInfo(SPI_GETHIGHCONTRAST, value.Size, ref value, 0)) return (false, null);
        var on = (value.Flags & HCF_HIGHCONTRASTON) != 0;
        var scheme = value.DefaultScheme != 0 ? global::System.Runtime.InteropServices.Marshal.PtrToStringUni(value.DefaultScheme) : null;
        return (on, scheme);
    }
}
