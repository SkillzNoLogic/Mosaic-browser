using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Mosaic.Core.Browser;

namespace Mosaic.App.Features.Privacy;

/// <summary>
/// Connects Settings › Privacy &amp; Security › Site Permissions to the engine area's store,
/// <c>model.SitePermissions</c> (<c>Entries()</c>, <c>Set(decision, permission, site)</c>,
/// <c>Changed</c>; <c>Mosaic.Core.Permissions.SitePermissionStore</c>).
/// </summary>
/// <remarks>
/// Bound by name at run time because the engine area's store reaches win-next separately from
/// this area; when both are in one build this can become a typed adapter with the same shape.
/// Until the store exists the section says site permissions are not available.
/// </remarks>
internal sealed class SitePermissionsAdapter : SitePermissionsSection.IStore
{
    private readonly HashSet<object> watched = new(ReferenceEqualityComparer.Instance);

    public event Action? Changed;

    /// <summary>The adapter if this build has the engine area's store, else null.</summary>
    public static SitePermissionsAdapter? IfAvailable() =>
        typeof(BrowserModel).GetProperty("SitePermissions") is null ? null : new SitePermissionsAdapter();

    private object? Store(BrowserModel model)
    {
        var store = typeof(BrowserModel).GetProperty("SitePermissions")?.GetValue(model);
        if (store is not null && watched.Add(store) && store.GetType().GetEvent("Changed") is { } changed)
        {
            // Action<SitePermissionChange>: a handler of the event's own type that ignores its argument.
            var invoke = changed.EventHandlerType!.GetMethod("Invoke")!;
            var parameter = Expression.Parameter(invoke.GetParameters()[0].ParameterType);
            var call = Expression.Invoke(Expression.Constant((Action)(() => Changed?.Invoke())));
            changed.AddEventHandler(store, Expression.Lambda(changed.EventHandlerType, call, parameter).Compile());
        }
        return store;
    }

    public IReadOnlyList<SitePermissionsSection.Entry> Entries(BrowserModel model)
    {
        if (Store(model) is not { } store || store.GetType().GetMethod("Entries", Type.EmptyTypes)?.Invoke(store, null) is not IEnumerable entries) return [];
        List<SitePermissionsSection.Entry> result = [];
        foreach (var entry in entries)
        {
            var type = entry.GetType();
            var site = type.GetProperty("Site")?.GetValue(entry) as string ?? "";
            var permission = type.GetProperty("Permission")?.GetValue(entry)?.ToString() ?? "";
            var decision = type.GetProperty("Decision")?.GetValue(entry)?.ToString();
            result.Add(new SitePermissionsSection.Entry(site, permission, Title(permission), Icon(permission), decision == "Allow"));
        }
        return result;
    }

    public void Set(BrowserModel model, SitePermissionsSection.Entry entry, bool? allow)
    {
        if (Store(model) is not { } store) return;
        var set = store.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(method => method.Name == "Set" && method.GetParameters().Length == 3);
        if (set is null) return;
        var parameters = set.GetParameters();
        var decisionType = Nullable.GetUnderlyingType(parameters[0].ParameterType) ?? parameters[0].ParameterType;
        object? decision = allow is null ? null : Enum.Parse(decisionType, allow.Value ? "Allow" : "Block");
        var permission = Enum.Parse(parameters[1].ParameterType, entry.Permission);
        set.Invoke(store, [decision, permission, entry.Site]);
    }

    private static string Title(string permission) => permission switch
    {
        "Popups" => "Pop-ups",
        _ => permission,
    };

    private static string Icon(string permission) => permission switch
    {
        "Camera" => "camera",
        "Microphone" => "mic",
        "Location" => "location",
        "Notifications" => "bell",
        "Popups" => "macwindow.on.rectangle",
        "Autoplay" => "play.rectangle",
        _ => "doc.on.clipboard",
    };
}
