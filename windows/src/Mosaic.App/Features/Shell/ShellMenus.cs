using System.Reflection;
using Microsoft.UI.Xaml.Controls;
using Mosaic.Core.Browser;

namespace Mosaic.App.Features.Shell;

/// <summary>
/// Sections other areas add to the shell's main menu (Chrome's ⋮, Edge's …), after the engine
/// items: <c>ShellMenus.Sections.Add(("engine", EngineMenus.PageCommands));</c>. The engine area's
/// page commands (find, zoom, print, save as PDF, screenshot, developer tools) are found by name
/// until it registers them itself.
/// </summary>
public static class ShellMenus
{
    public static readonly List<(string Area, Func<BrowserModel, IReadOnlyList<MenuFlyoutItemBase>> Items)> Sections = [];

    private static Func<BrowserModel, IReadOnlyList<MenuFlyoutItemBase>>? engine;
    private static bool looked;

    internal static IEnumerable<IReadOnlyList<MenuFlyoutItemBase>> For(BrowserModel model)
    {
        var sections = Sections.ToList();
        if (!sections.Any(s => s.Area == "engine") && EnginePageCommands() is { } pageCommands) sections.Insert(0, ("engine", pageCommands));
        foreach (var (_, items) in sections)
        {
            IReadOnlyList<MenuFlyoutItemBase>? list = null;
            try
            {
                list = items(model);
            }
            catch
            {
                // A section that fails leaves the rest of the menu working.
            }
            if (list is { Count: > 0 }) yield return list;
        }
    }

    /// <summary><c>Mosaic.App.Features.Engine.EngineMenus.PageCommands(BrowserModel)</c>, when that area is in the build.</summary>
    private static Func<BrowserModel, IReadOnlyList<MenuFlyoutItemBase>>? EnginePageCommands()
    {
        if (looked) return engine;
        looked = true;
        var method = typeof(ShellMenus).Assembly.GetType("Mosaic.App.Features.Engine.EngineMenus")
            ?.GetMethod("PageCommands", BindingFlags.Public | BindingFlags.Static, [typeof(BrowserModel)]);
        if (method is not null && typeof(IReadOnlyList<MenuFlyoutItemBase>).IsAssignableFrom(method.ReturnType))
        {
            engine = model => (IReadOnlyList<MenuFlyoutItemBase>)method.Invoke(null, [model])!;
        }
        return engine;
    }
}
