using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Mosaic.Core.Browser;
using Mosaic.Core.Tabs;

namespace Mosaic.App.Features.Tabs;

/// <summary>
/// The vertical tab list of the sidebar Mosaics (Zen/Arc, Edge's vertical tabs), drawn by the
/// tabs area and mounted as <c>FeatureMounts.Components["verticalTabList"]</c>: the current
/// workspace's pinned tabs as a grid of tiles, then its tabs and groups (coloured, collapsible
/// headers), sleeping tabs dimmed, the speaker for muted or playing tabs. Click selects,
/// middle-click closes, right-click opens the tab (or group) menu, and tabs and groups are
/// reordered by dragging (onto a group header: into the group; onto a pinned tile: pinned).
/// </summary>
public sealed class VerticalTabList : UserControl
{
    private readonly BrowserModel model;
    private readonly VariableSizedWrapGrid pinned = new()
    {
        Orientation = Orientation.Horizontal,
        ItemWidth = 46,
        ItemHeight = 40,
        Margin = new Thickness(4, 0, 4, 6),
    };
    private readonly StackPanel list = new() { Spacing = 1 };
    private readonly List<(BrowserTab Tab, PropertyChangedEventHandler Handler)> watched = [];
    private readonly Dictionary<BrowserTab, Action> refreshers = [];
    private bool attached;
    private bool rebuildQueued;

    public VerticalTabList(BrowserModel model)
    {
        this.model = model;
        AutomationProperties.SetName(this, "Tabs");

        var newTab = RowButton(Row(TabsStyle.Icon("plus", "+", 12), new TextBlock { Text = "New Tab", Foreground = TabsStyle.Secondary }, null, null));
        AutomationProperties.SetName(newTab, "New tab");
        newTab.Click += (_, _) => model.NewTab();
        // Dropping at the end of the list moves the tab last.
        newTab.AllowDrop = true;
        newTab.DragOver += (_, e) => TabDragDrop.AcceptMove(e);
        newTab.Drop += async (_, e) => await TabDragDrop.DropBefore(model, e, null);

        var content = new StackPanel { Padding = new Thickness(6, 2, 6, 8) };
        content.Children.Add(pinned);
        content.Children.Add(list);
        content.Children.Add(newTab);
        // Scroll bar Disabled (not just the scroll mode) so the content gets the list's width.
        Content = new ScrollViewer
        {
            Content = content,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        TabsViewState.VerticalTabListsCreated++;

        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        if (attached) return;
        attached = true;
        TabsViewState.VerticalTabLists++;
        model.TabOrganizationChanged += QueueRebuild;
        model.VisibleTabs.CollectionChanged += VisibleTabsChanged;
        model.PropertyChanged += ModelChanged;
        Rebuild();
    }

    private void Detach()
    {
        if (!attached) return;
        attached = false;
        TabsViewState.VerticalTabLists--;
        model.TabOrganizationChanged -= QueueRebuild;
        model.VisibleTabs.CollectionChanged -= VisibleTabsChanged;
        model.PropertyChanged -= ModelChanged;
        Release();
    }

    private void VisibleTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueRebuild();

    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrowserModel.SelectedTab))
        {
            foreach (var refresh in refreshers.Values) refresh();
        }
    }

    /// <summary>Several changes in one action (a move is a remove and an insert) rebuild once.</summary>
    private void QueueRebuild()
    {
        if (rebuildQueued || !attached) return;
        rebuildQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            rebuildQueued = false;
            if (attached) Rebuild();
        });
    }

    private void Release()
    {
        foreach (var (tab, handler) in watched) tab.PropertyChanged -= handler;
        watched.Clear();
        refreshers.Clear();
    }

    private void Rebuild()
    {
        try
        {
            RebuildCore();
        }
        catch (Exception error)
        {
            TabsViewState.Fail("verticalTabList", error);
        }
    }

    private void RebuildCore()
    {
        Release();
        pinned.Children.Clear();
        list.Children.Clear();
        foreach (var entry in model.TabStrip())
        {
            if (entry.Kind == TabStripEntryKind.GroupHeader && entry.Group is { } group)
            {
                list.Children.Add(GroupHeader(group));
            }
            else if (entry.Tab is { } tab)
            {
                if (tab.IsPinned) pinned.Children.Add(PinnedTile(tab));
                else if (!entry.IsHidden) list.Children.Add(TabRow(tab, entry.Group));
            }
        }
        pinned.Visibility = pinned.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TabsViewState.VerticalPinnedTiles = pinned.Children.Count;
        TabsViewState.VerticalGroupHeaders = list.Children.Count(c => c is Button { Tag: "group" });
        TabsViewState.VerticalTabRows = list.Children.Count - TabsViewState.VerticalGroupHeaders;
    }

    // ---- Tabs ----

    private Button TabRow(BrowserTab tab, TabGroup? group)
    {
        var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var icon = new ContentControl { Content = TabIcon(tab), IsTabStop = false };
        var audio = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        var close = new Button
        {
            Content = TabsStyle.Icon("xmark", "×", 9),
            Padding = new Thickness(5),
            Background = new SolidColorBrush(TabsStyle.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(close, "Close Tab (Ctrl+W)");
        close.Click += (_, _) => model.Close(tab);
        var row = RowButton(Row(icon, title, audio, close));
        if (group is not null)
        {
            row.Margin = new Thickness(10, 0, 0, 0);
            row.BorderBrush = TabsStyle.GroupBrush(group.Color);
            row.BorderThickness = new Thickness(2, 0, 0, 0);
        }

        void Refresh()
        {
            icon.Content = TabIcon(tab);
            title.Text = tab.DisplayTitle;
            title.FontWeight = tab.IsSelected ? FontWeights.SemiBold : FontWeights.Normal;
            row.Background = tab.IsSelected ? TabsStyle.Subtle : new SolidColorBrush(TabsStyle.Transparent);
            row.Opacity = tab.TabOpacity;
            audio.Content = tab.IsMuted ? TabsStyle.Icon("speaker.slash.fill", "muted", 11)
                : tab.IsPlayingAudio ? TabsStyle.Icon("speaker.wave.2.fill", "audio", 11)
                : null;
            close.Visibility = tab.IsSelected ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(close, $"Close {tab.DisplayTitle}");
            AutomationProperties.SetName(row, Describe(tab, group));
            ToolTipService.SetToolTip(row, tab.IsAsleep ? $"{tab.DisplayTitle} — unloaded to save memory; loads when selected" : tab.DisplayTitle);
        }
        Refresh();
        row.PointerEntered += (_, _) => close.Visibility = Visibility.Visible;
        row.PointerExited += (_, _) => close.Visibility = tab.IsSelected ? Visibility.Visible : Visibility.Collapsed;
        Wire(row, tab, Refresh, dropVertical: true);
        return row;
    }

    private Button PinnedTile(BrowserTab tab)
    {
        var tileIcon = new ContentControl { Content = TabIcon(tab, 18), IsTabStop = false };
        var tile = RowButton(tileIcon);
        tile.Width = 42;
        tile.Height = 36;
        tile.Padding = new Thickness(0);
        tile.HorizontalContentAlignment = HorizontalAlignment.Center;
        void Refresh()
        {
            tileIcon.Content = TabIcon(tab, 18);
            tile.Background = tab.IsSelected ? TabsStyle.Subtle : TabsStyle.Card;
            tile.BorderBrush = tab.IsSelected ? TabsStyle.Accent : TabsStyle.CardStroke;
            tile.BorderThickness = new Thickness(1);
            tile.Opacity = tab.TabOpacity;
            AutomationProperties.SetName(tile, Describe(tab, null));
            ToolTipService.SetToolTip(tile, tab.DisplayTitle);
        }
        Refresh();
        Wire(tile, tab, Refresh, dropVertical: false);
        // A tab dropped on a pinned tile is pinned next to it.
        tile.Drop += async (_, e) =>
        {
            if (await TabDragDrop.DraggedTabAsync(model, e) is { IsPinned: false } dragged)
            {
                model.SetPinned(true, dragged);
                model.MoveTabBefore(dragged, tab);
            }
        };
        return tile;
    }

    /// <summary>Select, middle-click close, menu, drag, drop, and live updates.</summary>
    private void Wire(Button view, BrowserTab tab, Action refresh, bool dropVertical)
    {
        view.Click += (_, _) => model.Select(tab);
        view.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(view).Properties.IsMiddleButtonPressed) return;
            e.Handled = true;
            model.Close(tab);
        }), handledEventsToo: true);
        view.ContextFlyout = TabsMenus.ForTab(model, tab);
        view.CanDrag = true;
        view.DragStarting += (_, e) => TabDragDrop.Start(e, tab);
        view.AllowDrop = true;
        view.DragOver += (_, e) => TabDragDrop.AcceptMove(e);
        if (dropVertical) view.Drop += async (_, e) => await TabDragDrop.DropOn(model, e, tab, view, vertical: true);

        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName is nameof(BrowserTab.DisplayTitle) or nameof(BrowserTab.IsSelected) or nameof(BrowserTab.IsAsleep)
                or nameof(BrowserTab.IsMuted) or nameof(BrowserTab.IsPlayingAudio) or nameof(BrowserTab.Engine) or nameof(BrowserTab.IsLoading))
            {
                refresh();
            }
        };
        tab.PropertyChanged += handler;
        watched.Add((tab, handler));
        refreshers[tab] = refresh;
    }

    // ---- Groups ----

    private Button GroupHeader(TabGroup group)
    {
        var count = model.TabsInGroup(group.Id).Count;
        var swatch = new Ellipse { Width = 10, Height = 10, Fill = TabsStyle.GroupBrush(group.Color), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock
        {
            Text = group.IsCollapsed ? $"{group.DisplayName} · {count}" : group.DisplayName,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var chevron = TabsStyle.Icon(group.IsCollapsed ? "chevron.right" : "chevron.down", group.IsCollapsed ? "›" : "⌄", 10);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var header = RowButton(Row(swatch, name, chevron, null));
        header.MinHeight = 28;
        header.Tag = "group";
        AutomationProperties.SetName(header, $"Group {group.DisplayName}, {TabsStyle.Plural(count, "tab", "tabs")}, {(group.IsCollapsed ? "collapsed" : "expanded")}");
        ToolTipService.SetToolTip(header, group.IsCollapsed ? "Expand group" : "Collapse group");
        header.Click += (_, _) => model.ToggleGroupCollapsed(group.Id);
        header.ContextFlyout = TabsMenus.ForGroup(model, group);
        header.CanDrag = true;
        header.DragStarting += (_, e) => TabDragDrop.StartGroup(e, group.Id);
        header.AllowDrop = true;
        header.DragOver += (_, e) => TabDragDrop.AcceptMove(e);
        header.Drop += async (_, e) =>
        {
            if (await TabDragDrop.DraggedTabAsync(model, e) is { } tab) model.AddTabToGroup(tab, group.Id);
            else if (await TabDragDrop.DraggedGroupAsync(e) is { } other && other != group.Id)
            {
                model.MoveGroupBefore(other, model.TabsInGroup(group.Id).FirstOrDefault());
            }
        };
        return header;
    }

    // ---- Pieces ----

    private static Grid Row(FrameworkElement icon, FrameworkElement title, FrameworkElement? trailing, FrameworkElement? end)
    {
        var grid = new Grid { ColumnSpacing = 8, MinHeight = 30 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);
        if (trailing is not null)
        {
            Grid.SetColumn(trailing, 2);
            grid.Children.Add(trailing);
        }
        if (end is not null)
        {
            Grid.SetColumn(end, 3);
            grid.Children.Add(end);
        }
        return grid;
    }

    private static Button RowButton(object content) => new()
    {
        Content = content,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Padding = new Thickness(8, 2, 4, 2),
        Background = new SolidColorBrush(TabsStyle.Transparent),
        BorderThickness = new Thickness(0),
        CornerRadius = new CornerRadius(6),
    };

    /// <summary>The site's initial on a tile, with the engine's dot.</summary>
    private static FrameworkElement TabIcon(BrowserTab tab, double size = 16)
    {
        var host = Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : tab.DisplayTitle;
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        var letter = tab.IsStartPage || host.Length == 0 ? "+" : host[..1].ToUpperInvariant();
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = TabsStyle.Subtle,
            Child = new TextBlock { Text = letter, FontSize = size * 0.62, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        grid.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = TabsStyle.EngineBrush(tab.Engine),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -2, -2),
        });
        return grid;
    }

    private string Describe(BrowserTab tab, TabGroup? group)
    {
        var parts = new List<string> { tab.AccessibleName };
        if (tab.IsSelected) parts.Add("selected");
        if (tab.IsPinned) parts.Add("pinned");
        if (group is not null) parts.Add($"group {group.DisplayName}");
        if (tab.IsMuted) parts.Add("muted");
        else if (tab.IsPlayingAudio) parts.Add("playing audio");
        if (tab.IsAsleep) parts.Add("unloaded");
        return string.Join(", ", parts);
    }
}
