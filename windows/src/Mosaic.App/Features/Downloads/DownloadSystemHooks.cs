using Mosaic.Core.WindowsIntegration;

namespace Mosaic.App.Features.Downloads;

/// <summary>
/// Notifications and taskbar progress for downloads, through the system area's shared services:
/// <see cref="UserNotifications"/> (one Windows App SDK registration for the whole app) and
/// <see cref="TaskbarProgress"/> (the taskbar button combines every source's progress).
/// </summary>
internal static class DownloadSystemHooks
{
    public const string Area = "downloads";
    public const string DownloadArgument = "download";

    public static void ShowNotification(string title, string body, Guid id) =>
        UserNotifications.Post(new NotificationRequest(Area, title, body)
        {
            Arguments = new Dictionary<string, string> { [DownloadArgument] = id.ToString() },
            Tag = id.ToString(),
        });

    public static void ShowTaskbarProgress(int activeCount, double? progress)
    {
        if (activeCount == 0) TaskbarProgress.Clear(Area);
        else if (progress is { } value) TaskbarProgress.Set(Area, TaskbarProgressState.Normal, value);
        else TaskbarProgress.Set(Area, TaskbarProgressState.Indeterminate);
    }
}
