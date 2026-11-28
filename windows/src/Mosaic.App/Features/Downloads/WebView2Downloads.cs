using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
using Mosaic.Core.Downloads;
using WebView2Control = Microsoft.UI.Xaml.Controls.WebView2;

namespace Mosaic.App.Features.Downloads;

/// <summary>
/// Chromium (WebView2) downloads into Mosaic's download manager: <c>DownloadStarting</c> with a
/// deferral while Mosaic decides (Free Download Manager, duplicate, where to save), then the
/// operation's progress and state.
/// </summary>
/// <remarks>
/// <para>Every tab's WebView2 is attached as the tab gets its Chromium browser (see
/// <c>DownloadsMounts</c>); <see cref="Attach(CoreWebView2, Guid?, bool)"/> is safe to call more than once.</para>
/// <para>WebView2 has no API to start a download of a URL (CEF's <c>StartDownload</c>), which
/// retries and the <c>download</c> automation command need. <see cref="StartDownload"/> navigates
/// a hidden helper WebView2 (same environment and profile) to the URL: if the server sends a
/// file, its <c>DownloadStarting</c> reaches the manager as usual; if it turns out to be a page,
/// the manager downloads it with Gecko instead (<see cref="DownloadManager.ChromiumStartFailed"/>).</para>
/// </remarks>
internal sealed class WebView2Downloads(DownloadManager manager, nint window) : IChromiumDownloadService
{
    private static readonly TimeSpan HelperPatience = TimeSpan.FromSeconds(30);

    private readonly ConditionalWeakTable<CoreWebView2, object> attached = [];
    private readonly ConditionalWeakTable<WebView2Control, object> attachedControls = [];
    /// <summary>Tabs named by the second of two handlers for one download (see <see cref="OnDownloadStarting"/>).</summary>
    private readonly ConditionalWeakTable<CoreWebView2DownloadStartingEventArgs, object> tabHints = [];
    private readonly Dictionary<string, Guid> tabHintsByUrl = [];
    private CoreWebView2Environment? environment;
    private CoreWebView2Profile? profile;
    private CoreWebView2Controller? helper;
    private Task<CoreWebView2Controller?>? creatingHelper;
    private readonly SemaphoreSlim helperTurn = new(1, 1);
    /// <summary>The URL the helper is fetching, and what became of it (true: a download started).</summary>
    private (string Url, TaskCompletionSource<bool> Outcome)? helperJob;

    public string? UserAgent { get; private set; }

    /// <summary>
    /// Starts sending <paramref name="core"/>'s downloads to Mosaic, as started from the tab
    /// <paramref name="tabId"/> (if any). Safe to call more than once.
    /// </summary>
    public void Attach(CoreWebView2 core, Guid? tabId = null, bool isHelper = false)
    {
        if (attached.TryGetValue(core, out _)) return;
        attached.Add(core, new object());
        environment ??= core.Environment;
        profile ??= core.Profile;
        UserAgent ??= core.Settings.UserAgent;
        // Download checks stay on this PC, as in Gecko (the agent turns off its remote
        // reputation check): no SmartScreen look-up of every file. Windows still checks a file
        // when it is opened, because it carries the Mark of the Web.
        try { core.Settings.IsReputationCheckingRequired = false; }
        catch (Exception) { }
        // The tab and helper are captured here: WinRT may hand out a different wrapper object
        // for the same CoreWebView2 elsewhere, so they are never looked up by identity.
        core.DownloadStarting += (sender, args) => OnDownloadStarting(sender, args, tabId, isHelper);
    }

    /// <summary>Attaches a tab's WebView2 control, now or once its CoreWebView2 exists.</summary>
    public void Attach(WebView2Control control, Guid tabId)
    {
        if (attachedControls.TryGetValue(control, out _)) return;
        attachedControls.Add(control, new object());
        if (control.CoreWebView2 is { } core)
        {
            Attach(core, tabId);
            return;
        }
        void Initialized(WebView2Control sender, Microsoft.UI.Xaml.Controls.CoreWebView2InitializedEventArgs args)
        {
            sender.CoreWebView2Initialized -= Initialized;
            if (args.Exception is null && sender.CoreWebView2 is { } ready) Attach(ready, tabId);
        }
        control.CoreWebView2Initialized += Initialized;
    }

    private async void OnDownloadStarting(CoreWebView2 sender, CoreWebView2DownloadStartingEventArgs args, Guid? tabId, bool fromHelper)
    {
        // The same CoreWebView2 can be attached twice: by winui (DownloadsMounts.AttachChromium,
        // no tab known) and by its tab here. The first handler takes the download; a later one
        // only leaves the tab behind for it.
        if (args.Handled)
        {
            if (tabId is { } tab)
            {
                tabHints.AddOrUpdate(args, tab);
                tabHintsByUrl[args.DownloadOperation.Uri] = tab;
            }
            return;
        }
        // Mosaic shows downloads in its own list, never Edge's download flyout.
        args.Handled = true;
        var deferral = args.GetDeferral();
        try
        {
            // Lets the other handlers of this event run first (they run during the raise).
            await Task.Yield();
            if (tabId is null)
            {
                if (tabHints.TryGetValue(args, out var hint)) tabId = (Guid)hint;
                else if (tabHintsByUrl.TryGetValue(args.DownloadOperation.Uri, out var byUrl)) tabId = byUrl;
            }
            tabHintsByUrl.Remove(args.DownloadOperation.Uri);
            var operation = args.DownloadOperation;
            var download = new WebView2Download(operation);
            var suggested = DownloadFileName.FromContentDisposition(operation.ContentDisposition)
                ?? (string.IsNullOrEmpty(args.ResultFilePath) ? null : Path.GetFileName(args.ResultFilePath));
            string? requested = null;
            if (fromHelper && helperJob is { } job)
            {
                requested = job.Url;
                job.Outcome.TrySetResult(true);
            }
            var path = await manager.ChromiumStartingAsync(
                download, suggested, fromHelper ? null : sender.Source, requested, tabId);
            if (path is null)
            {
                args.Cancel = true;
                return;
            }
            args.ResultFilePath = path;
            operation.BytesReceivedChanged += (_, _) => manager.ChromiumUpdated(download);
            operation.StateChanged += (_, _) => manager.ChromiumUpdated(download);
            manager.ChromiumUpdated(download);
        }
        catch (Exception)
        {
            args.Cancel = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ---- IChromiumDownloadService ----

    public bool StartDownload(string url)
    {
        if (environment is null || window == 0) return false;
        _ = FetchWithHelperAsync(url);
        return true;
    }

    /// <summary>One URL at a time: navigate the helper and wait for a download, a page, or nothing.</summary>
    private async Task FetchWithHelperAsync(string url)
    {
        await helperTurn.WaitAsync();
        try
        {
            var controller = await (creatingHelper ??= CreateHelperAsync());
            if (controller is null)
            {
                manager.ChromiumStartFailed(url);
                return;
            }
            var outcome = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            helperJob = (url, outcome);
            controller.CoreWebView2.Navigate(url);
            var finished = await Task.WhenAny(outcome.Task, Task.Delay(HelperPatience));
            // A URL that is a page (not a file), or that never answered, is downloaded by Gecko.
            if (finished != outcome.Task || !outcome.Task.Result) manager.ChromiumStartFailed(url);
        }
        finally
        {
            helperJob = null;
            helperTurn.Release();
        }
    }

    private async Task<CoreWebView2Controller?> CreateHelperAsync()
    {
        if (environment is null) return null;
        try
        {
            var controller = await environment.CreateCoreWebView2ControllerAsync(
                CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)window));
            controller.IsVisible = false;
            controller.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            controller.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            controller.CoreWebView2.NavigationCompleted += (_, args) =>
            {
                // A page that loaded (rather than a file) is not a download. A navigation that turns
                // into a download completes unsuccessfully, after DownloadStarting has answered.
                if (args.IsSuccess) helperJob?.Outcome.TrySetResult(false);
            };
            Attach(controller.CoreWebView2, isHelper: true);
            helper = controller;
            return controller;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<string?> CookiesAsync(string url)
    {
        if (profile?.CookieManager is not { } cookies) return null;
        try
        {
            var list = await cookies.GetCookiesAsync(url);
            return string.Join("; ", list.Select(cookie => $"{cookie.Name}={cookie.Value}"));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Closes the helper (window closing).</summary>
    public void Close()
    {
        helper?.Close();
        helper = null;
    }
}

/// <summary><see cref="IChromiumDownload"/> over WebView2's download operation.</summary>
internal sealed class WebView2Download(CoreWebView2DownloadOperation operation) : IChromiumDownload
{
    public string Url => operation.Uri;
    public string ResultFilePath => operation.ResultFilePath;
    public string? MimeType => operation.MimeType;
    public long TotalBytes => operation.TotalBytesToReceive is var total && total > 0 ? total : -1;
    public long ReceivedBytes => operation.BytesReceived;
    public bool CanResume => operation.CanResume;

    public ChromiumDownloadState State => operation.State switch
    {
        CoreWebView2DownloadState.Completed => ChromiumDownloadState.Completed,
        CoreWebView2DownloadState.InProgress => ChromiumDownloadState.InProgress,
        // Pausing and cancelling are interruptions with a reason, in WebView2.
        _ => operation.InterruptReason switch
        {
            CoreWebView2DownloadInterruptReason.UserPaused => ChromiumDownloadState.Paused,
            CoreWebView2DownloadInterruptReason.UserCanceled => ChromiumDownloadState.Cancelled,
            _ => ChromiumDownloadState.Interrupted,
        },
    };

    public string? InterruptReason => operation.State == CoreWebView2DownloadState.Interrupted
        ? Describe(operation.InterruptReason)
        : null;

    public void Pause() => operation.Pause();
    public void Resume() => operation.Resume();
    public void Cancel() => operation.Cancel();

    internal static string Describe(CoreWebView2DownloadInterruptReason reason) => reason switch
    {
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "Could not write the file (access denied)",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "The disk is full",
        CoreWebView2DownloadInterruptReason.FileNameTooLong => "The file name is too long",
        CoreWebView2DownloadInterruptReason.FileTooLarge => "The file is too large for this drive",
        CoreWebView2DownloadInterruptReason.FileMalicious => "Blocked: the file may be dangerous",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "Blocked by policy",
        CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "Blocked by a security check (antivirus)",
        CoreWebView2DownloadInterruptReason.FileFailed or CoreWebView2DownloadInterruptReason.FileTransientError
            or CoreWebView2DownloadInterruptReason.FileTooShort or CoreWebView2DownloadInterruptReason.FileHashMismatch
            => "Could not write the file",
        CoreWebView2DownloadInterruptReason.NetworkTimeout => "The connection timed out",
        CoreWebView2DownloadInterruptReason.NetworkDisconnected => "The network was disconnected",
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkServerDown
            or CoreWebView2DownloadInterruptReason.NetworkInvalidRequest => "Network error",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized => "The server needs you to sign in",
        CoreWebView2DownloadInterruptReason.ServerForbidden => "The server refused the download",
        CoreWebView2DownloadInterruptReason.ServerCertificateProblem => "The server's certificate is not valid",
        CoreWebView2DownloadInterruptReason.ServerNoRange => "The server cannot continue the download",
        CoreWebView2DownloadInterruptReason.ServerFailed or CoreWebView2DownloadInterruptReason.ServerBadContent
            or CoreWebView2DownloadInterruptReason.ServerUnexpectedResponse
            or CoreWebView2DownloadInterruptReason.ServerContentLengthMismatch
            or CoreWebView2DownloadInterruptReason.ServerCrossOriginRedirect => "Server error",
        CoreWebView2DownloadInterruptReason.UserShutdown => "Interrupted when Mosaic quit",
        CoreWebView2DownloadInterruptReason.DownloadProcessCrashed => "The download stopped unexpectedly",
        _ => "Download failed",
    };
}
