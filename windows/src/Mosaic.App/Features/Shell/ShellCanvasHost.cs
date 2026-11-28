using Mosaic.Core.Canvas;
using Mosaic.Core.Shell;
using CanvasLayout = Mosaic.Core.Canvas.Interim.MosaicLayout;
using CanvasPreset = Mosaic.Core.Canvas.Interim.MosaicPresetID;

namespace Mosaic.App.Features.Shell;

/// <summary>
/// The shell's Mosaic store as the canvas area's layout host, so the layout editor and the
/// Gradient Studio edit the real window live. The canvas still builds against its interim copy
/// of the layout model (<c>Mosaic.Core.Canvas.Interim</c>); both write the same JSON, so layouts
/// cross over through it losslessly.
/// </summary>
/// <remarks>
/// When the canvas area deletes its <c>Interim</c> folder (its <c>ICanvasLayoutHost</c> then
/// speaks <see cref="MosaicLayout"/>), replace this class with
/// <c>new MosaicStoreHost(model.Mosaics)</c> in <see cref="ShellMounts"/>.
/// </remarks>
internal sealed class ShellCanvasHost(MosaicStore store) : ICanvasLayoutHost
{
    public CanvasPreset ActivePreset => (CanvasPreset)(int)store.ActivePreset;

    public CanvasLayout Layout => CanvasLayout.FromJson(store.Layout.JsonText(pretty: false));

    public void ReplaceActiveLayout(CanvasLayout layout) => store.ReplaceActiveLayout(MosaicLayout.FromJson(layout.JsonText(pretty: false)));

    public void ApplyPreset(CanvasPreset preset) => store.Apply((MosaicPresetID)(int)preset);

    public void RestoreDefaults(CanvasPreset preset) => store.RestoreDefaults((MosaicPresetID)(int)preset);

    public bool IsCustomized(CanvasPreset preset) => store.IsCustomized((MosaicPresetID)(int)preset);

    public event Action? LayoutChanged
    {
        add => store.Changed += value;
        remove => store.Changed -= value;
    }
}
