using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mosaic.App.Features.Canvas;
using Mosaic.Core.Browser;
using Mosaic.Core.Canvas;

namespace Mosaic.App.Features.Productivity;

/// <summary>
/// The New Tab page's background as the Mosaic configures it (canvas: its own gradient, the
/// window's for the current workspace, or none), drawn with canvas's <see cref="GradientBackground"/>
/// behind Speed Dial. Collapsed when the New Tab page uses the plain page colour.
/// </summary>
internal sealed class NewTabBackdrop : Grid
{
    private readonly BrowserModel model;
    private GradientBackground? background;

    public NewTabBackdrop(BrowserModel model)
    {
        this.model = model;
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            model.ShellChanged += Update;
            model.PropertyChanged += ModelChanged;
            Update();
        };
        Unloaded += (_, _) =>
        {
            model.ShellChanged -= Update;
            model.PropertyChanged -= ModelChanged;
        };
    }

    /// <summary>Whether a configured background is drawn (for automation).</summary>
    public bool IsPainting => Visibility == Visibility.Visible && background is not null;

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserModel.SelectedWorkspace)) Update();
    }

    private void Update()
    {
        try
        {
            UpdateCore();
        }
        catch (Exception)
        {
            // The window is closing.
        }
    }

    private void UpdateCore()
    {
        var workspace = model.SelectedWorkspace.Id.ToString().ToUpperInvariant();
        if (model.Mosaics.Layout.Appearance.NewTabSpec(workspace) is not { } spec)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        if (background is null)
        {
            background = new GradientBackground(spec);
            Children.Add(background);
        }
        else
        {
            background.Spec = spec;
        }
        Visibility = Visibility.Visible;
    }
}
