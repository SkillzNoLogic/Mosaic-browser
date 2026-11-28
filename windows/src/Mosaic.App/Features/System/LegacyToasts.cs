using System.Security;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Mosaic.Core.WindowsIntegration;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Mosaic.App.Features.System;

/// <summary>
/// The second tier for notifications when Windows App SDK's app notifications are unavailable
/// (e.g. not supported for this self-contained, unpackaged app): classic Windows toasts through
/// ToastNotificationManager, with Mosaic's AppUserModelID registered per user under
/// <c>HKCU\Software\Classes\AppUserModelId\Mosaic.Browser</c> (display name and icon), which is
/// how unpackaged apps identify themselves to the notification platform. Clicks reach Mosaic
/// while it is running (the toast's Activated event); a click after Mosaic quit only opens the
/// Action Center entry.
/// </summary>
internal sealed class LegacyToasts
{
    public const string AppId = "Mosaic.Browser";

    private readonly ToastNotifier notifier;
    private readonly DispatcherQueue? dispatcher;
    private readonly Action<NotificationActivation> deliver;

    private LegacyToasts(ToastNotifier notifier, DispatcherQueue? dispatcher, Action<NotificationActivation> deliver)
    {
        this.notifier = notifier;
        this.dispatcher = dispatcher;
        this.deliver = deliver;
    }

    public static LegacyToasts? TryCreate(DispatcherQueue? dispatcher, Action<NotificationActivation> deliver)
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}", writable: true))
            {
                key.SetValue("DisplayName", "Mosaic");
                var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Mosaic.png");
                if (File.Exists(icon)) key.SetValue("IconUri", icon);
            }
            return new LegacyToasts(ToastNotificationManager.CreateToastNotifier(AppId), dispatcher, deliver);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string Status
    {
        get
        {
            try
            {
                return notifier.Setting == NotificationSetting.Enabled ? "ready (Windows toast)" : "disabled: " + notifier.Setting;
            }
            catch (Exception error)
            {
                return "failed: " + error.Message;
            }
        }
    }

    public NotificationResult Show(NotificationRequest request)
    {
        var status = Status;
        if (!status.StartsWith("ready", StringComparison.Ordinal)) return new NotificationResult(false, status);

        var arguments = new Dictionary<string, string>(request.Arguments) { [UserNotifications.AreaArgument] = request.Area };
        var launch = string.Join(";", arguments.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        var xml = $"""
            <toast launch="{SecurityElement.Escape(launch)}">
              <visual><binding template="ToastGeneric">
                <text>{SecurityElement.Escape(request.Title)}</text>
                {(request.Body.Length > 0 ? $"<text>{SecurityElement.Escape(request.Body)}</text>" : "")}
              </binding></visual>
              {(request.Silent ? "<audio silent=\"true\"/>" : "")}
            </toast>
            """;
        var document = new XmlDocument();
        document.LoadXml(xml);
        var toast = new ToastNotification(document) { Group = request.Area };
        if (request.Tag is { Length: > 0 } tag) toast.Tag = tag.Length > 64 ? tag[..64] : tag;
        toast.Activated += (_, args) =>
        {
            var received = new Dictionary<string, string>();
            if (args is ToastActivatedEventArgs activated)
                foreach (var pair in activated.Arguments.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = pair.Split('=', 2);
                    received[Uri.UnescapeDataString(parts[0])] = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
                }
            deliver(new NotificationActivation(received, new Dictionary<string, string>()));
        };
        notifier.Show(toast);
        return new NotificationResult(true, "shown (Windows toast)");
    }

    public void Remove(string area, string tag)
    {
        try { ToastNotificationManager.History.Remove(tag, area, AppId); }
        catch (Exception) { /* nothing to remove */ }
    }
}
