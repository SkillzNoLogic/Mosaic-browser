using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Mosaic.Core.Browser;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Mosaic.App.Features.Productivity;

/// <summary>
/// Automation <c>renderProductivityView</c> &lt;name&gt; with "out": draws one of the area's views
/// into a PNG, so CI can show views the current Mosaic does not place (names: shortcutsSettings,
/// speedDial, readerControls, paletteView). The palette itself is best seen in a window
/// <c>screenshot</c> after <c>palette open</c>. Also the "productivityUi" <c>dump</c> key.
/// </summary>
internal static class ProductivityRender
{
    private static Window? window;

    public static void Register(Window mainWindow)
    {
        window = mainWindow;
        AutomationRegistry.Register(HandleAsync);
        AutomationRegistry.RegisterState("productivityUi", _ => new JsonObject
        {
            ["dispatch"] = ProductivityStartup.Dispatch,
            ["acceleratorsTakenOver"] = new JsonArray(ProductivityStartup.TakenOver.Select(t => (JsonNode)t).ToArray()),
            ["speedDialOnStartPage"] = SpeedDialView.Embedded is not null,
            ["speedDialTiles"] = SpeedDialView.Embedded?.TileCount ?? -1,
            ["newTabBackground"] = SpeedDialView.EmbeddedBackdrop?.IsPainting ?? false,
            ["paletteCovering"] = FeatureMounts.PageCovers.Contains(CommandPaletteHost.CoverId),
            ["readerComponentRegistered"] = FeatureMounts.Components.ContainsKey("reader"),
            ["readerButtons"] = new JsonArray(ReaderButton.Live.Select(b => (JsonNode)new JsonObject
            {
                ["enabled"] = b.IsReaderEnabled,
                ["on"] = b.IsReaderOn,
                ["visible"] = b.Visibility == Visibility.Visible && b.ActualWidth > 0,
            }).ToArray()),
        });
    }

    private static async Task<AutomationReply?> HandleAsync(BrowserModel model, string command, string value, string? output)
    {
        if (command != "renderProductivityView") return null;
        if (output is null) return AutomationRegistry.Error("renderProductivityView needs \"out\": the PNG to write.");
        if (window?.Content?.XamlRoot is not { } root) return AutomationRegistry.Error("The window has no content yet.");
        await model.Productivity.StartAsync();
        (FrameworkElement? view, double width, double height) = value switch
        {
            "shortcutsSettings" => ((FrameworkElement?)new ShortcutsSettingsPage(model), 820d, 1400d),
            "speedDial" => (new SpeedDialView(model), 820d, 420d),
            "readerControls" => (new Border { Padding = new Thickness(16), Child = new ReaderSettingsPanel(model.Productivity.Reader) }, 320d, 360d),
            "paletteView" => (PaletteView(model), 760d, 560d),
            _ => (null, 0d, 0d),
        };
        if (view is null) return AutomationRegistry.Error($"Unknown view \"{value}\".");
        var host = new Grid
        {
            Width = width,
            Height = height,
            Background = ProductivityStyle.Resource("SolidBackgroundFillColorBaseBrush", Windows.UI.Color.FromArgb(0xFF, 0x20, 0x20, 0x20)),
            RequestedTheme = (window.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        host.Children.Add(view);
        var popup = new Popup { XamlRoot = root, Child = host };
        FeatureMounts.CoverPage("productivity.render", true);
        try
        {
            popup.IsOpen = true;
            await Task.Delay(500);  // layout and Loaded handlers
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(host);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            var scale = root.RasterizationScale;
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96 * scale, 96 * scale, pixels);
            await encoder.FlushAsync();
            stream.Seek(0);
            var bytes = new byte[stream.Size];
            await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
            await File.WriteAllBytesAsync(output, bytes);
            return AutomationRegistry.Ok();
        }
        finally
        {
            popup.IsOpen = false;
            popup.Child = null;
            FeatureMounts.CoverPage("productivity.render", false);
        }
    }

    /// <summary>The palette's panel with the current query's results, outside its popup.</summary>
    private static FrameworkElement PaletteView(BrowserModel model)
    {
        var view = new CommandPaletteView(model);
        view.Loaded += (_, _) => view.Shown();
        return view;
    }
}
