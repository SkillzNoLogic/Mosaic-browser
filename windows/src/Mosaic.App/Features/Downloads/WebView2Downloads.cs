using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
using Mosaic.Core.Browser;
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
/// a new hidden helper WebView2 (same environment and profile) to the URL: if the server sends a
/// file, its <c>DownloadStarting</c> reaches the manager as usual; if it turns out to be a page,
/// the manager downloads it with Gecko instead (<see cref="DownloadManager.ChromiumStartFailed"/>).</para>
/// </remarks>
internal sealed class WebView2Downloads(
    DownloadManager manager, nint window, bool reputationChecks, Func<Task<CoreWebView2Environment>>? environmentSource = null,
    Func<string, IChromiumBrowser>? browserFactory = null)
    : IChromiumDownloadService
{
    private static readonly TimeSpan HelperPatience = TimeSpan.FromSeconds(30);

    private readonly ConditionalWeakTable<CoreWebView2, object> attached = [];
    private readonly ConditionalWeakTable<WebView2Control, object> attachedControls = [];
    /// <summary>Tabs named by the second of two handlers for one download (see <see cref="OnDownloadStarting"/>).</summary>
    private readonly ConditionalWeakTable<CoreWebView2DownloadStartingEventArgs, object> tabHints = [];
    private readonly Dictionary<string, Guid> tabHintsByUrl = [];
    private CoreWebView2Environment? environment;
    private CoreWebView2Profile? profile;
    /// <summary>Hidden helpers still alive (each one's download may still be running).</summary>
    private readonly List<CoreWebView2Controller> helpers = [];
    private readonly SemaphoreSlim helperTurn = new(1, 1);
    /// <summary>The URL the helper is fetching, and what became of it (true: a download started).</summary>
    private HelperJob? helperJob;

    private sealed class HelperJob(string url)
    {
        public string Url { get; } = url;
        public TaskCompletionSource<bool> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WebView2Download? Download { get; set; }
    }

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
        // Microsoft Defender SmartScreen stays on (WebView2's default): it protects people from
        // malware. Only isolated scripted runs turn it off (see DownloadsMounts.ReputationChecks),
        // since the runner's verdicts for test files would hold them back.
        if (!reputationChecks)
        {
            try { core.Settings.IsReputationCheckingRequired = false; }
            catch (Exception) { }
        }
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
        // async void, raised by WebView2: nothing may escape, or the app ends.
        try
        {
            await TakeDownloadAsync(sender, args, tabId, fromHelper);
        }
        catch (Exception error)
        {
            global::System.Diagnostics.Trace.TraceError($"[Downloads] DownloadStarting failed: {error}");
        }
    }

    private async Task TakeDownloadAsync(CoreWebView2 sender, CoreWebView2DownloadStartingEventArgs args, Guid? tabId, bool fromHelper)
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
        // The helper's URL turned out to be a file: settled now, before anything can race it.
        var operation = args.DownloadOperation;
        var download = new WebView2Download(operation, sender);
        string? requested = null;
        // The helper is a hidden browser of the Chromium engine (attached through AttachChromium,
        // so with no tab): recognised by the URL it was sent to.
        if (!fromHelper && tabId is null && helperJob is { } current &&
            (operation.Uri == current.Url || SafeSource(sender) is { } source && (source == current.Url || source == "about:blank")))
        {
            fromHelper = true;
        }
        if (fromHelper && helperJob is { } job)
        {
            requested = job.Url;
            job.Download = download; // keeps its helper alive while it runs
            job.Outcome.TrySetResult(true);
        }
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
            var suggested = DownloadFileName.FromContentDisposition(operation.ContentDisposition)
                ?? (string.IsNullOrEmpty(args.ResultFilePath) ? null : Path.GetFileName(args.ResultFilePath));
            var path = await manager.ChromiumStartingAsync(
                download, suggested, fromHelper ? null : sender.Source, requested, tabId);
            if (path is null)
            {
                args.Cancel = true;
                return;
            }
            args.ResultFilePath = path;
            operation.BytesReceivedChanged += (_, _) =>
            {
                Safely(() => manager.ChromiumUpdated(download));
                WatchForVerdict(download);
            };
            operation.StateChanged += (_, _) => Safely(() => manager.ChromiumUpdated(download));
            manager.ChromiumUpdated(download);
        }
        catch (Exception error)
        {
            global::System.Diagnostics.Trace.TraceError($"[Downloads] Taking a download failed: {error}");
            Safely(() => args.Cancel = true);
        }
        finally
        {
            Safely(deferral.Complete);
        }
    }

    private static string? SafeSource(CoreWebView2 core)
    {
        try { return core.Source; }
        catch (Exception) { return null; }
    }

    private static void Safely(Action action)
    {
        try { action(); }
        catch (Exception error) { global::System.Diagnostics.Trace.TraceError($"[Downloads] {error.Message}"); }
    }

    /// <summary>How long a fully received file may sit unfinished before it counts as held back.</summary>
    private static readonly TimeSpan VerdictPatience = TimeSpan.FromSeconds(8);

    /// <summary>
    /// SmartScreen holds a flagged file (all bytes received, still "in progress") until someone
    /// chooses Keep or Delete in WebView2's own panel, which Mosaic hides. Rather than leave the
    /// item looking stuck, it is shown as flagged, with a Review action that opens that panel.
    /// </summary>
    private async void WatchForVerdict(WebView2Download download)
    {
        // async void: nothing may escape (a finished operation's properties can throw once
        // WebView2 has let it go, which would end the app).
        try
        {
            if (download.IsWatched || download.TotalBytes <= 0 || download.ReceivedBytes < download.TotalBytes) return;
            download.IsWatched = true;
            await Task.Delay(VerdictPatience);
            if (download.State != ChromiumDownloadState.InProgress || download.ReceivedBytes < download.TotalBytes) return;
            download.IsHeldBack = true;
            manager.ChromiumUpdated(download);
        }
        catch (Exception)
        {
        }
    }

    // ---- IChromiumDownloadService ----

    public bool StartDownload(string url)
    {
        // Before any Chromium tab exists the shared environment is not known yet; the engine
        // creates it on request (environmentSource), so the download still starts in Chromium.
        if ((environment is null && environmentSource is null) || window == 0) return false;
        _ = FetchWithHelperAsync(url);
        return true;
    }

    /// <summary>
    /// One URL at a time, each in a new hidden helper: Chromium blocks a page from starting a
    /// second download on its own ("multiple automatic downloads"), so a helper is never reused.
    /// It is closed once its download is over (or at once when there was none).
    /// </summary>
    private async Task FetchWithHelperAsync(string url)
    {
        await helperTurn.WaitAsync();
        try
        {
            // A helper that never answers (seen once on an ARM64 runner, with a fresh profile)
            // gets one more try with a new helper before Gecko takes the download.
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var outcome = await TryHelperAsync(url, attempt);
                if (outcome == true) return;
                if (outcome == false) break;
            }
            manager.ChromiumStartFailed(url);
        }
        finally
        {
            helperTurn.Release();
        }
    }

    /// <summary>True: a download started; false: the URL is a page; null: no answer.</summary>
    private async Task<bool?> TryHelperAsync(string url, int attempt)
    {
        CoreWebView2Controller? controller = null;
        HelperJob? job = null;
        try
        {
            Trace($"helper: fetching {url}, try {attempt} (environment {(environment is null ? "not yet known" : "known")})");
            if (browserFactory is not null) return await TryHelperBrowserAsync(url);
            controller = await CreateHelperAsync();
            Trace($"helper: {(controller is null ? "unavailable" : "ready")}");
            if (controller is null) return false;
            job = new HelperJob(url);
            helperJob = job;
            controller.CoreWebView2.Navigate(url);
            var finished = await Task.WhenAny(job.Outcome.Task, Task.Delay(HelperPatience));
            bool? result = finished == job.Outcome.Task ? job.Outcome.Task.Result : null;
            Trace($"helper: {url} {(result == true ? "is a file" : result == false ? "is a page" : "did not answer")}");
            return result;
        }
        catch (Exception error)
        {
            Trace($"helper: {url} failed: {error.Message}");
            return false;
        }
        finally
        {
            helperJob = null;
            if (controller is not null) _ = CloseWhenDoneAsync(controller, job?.Download);
        }
    }

    /// <summary>
    /// The helper as a hidden browser of the Chromium engine (the same control and set-up as a
    /// tab's, never shown): sent to <paramref name="url"/>, then closed once its download is over.
    /// </summary>
    private async Task<bool?> TryHelperBrowserAsync(string url)
    {
        var job = new HelperJob(url);
        helperJob = job;
        IChromiumBrowser? browser = null;
        try
        {
            browser = browserFactory!(url);
            browser.LoadStateChanged += state =>
            {
                // A page that loaded (rather than a file) is not a download, unless DownloadStarting follows.
                if (state.IsLoading) return;
                Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(
                    _ => job.Outcome.TrySetResult(false), TaskScheduler.FromCurrentSynchronizationContext());
            };
            browser.Failed += _ => job.Outcome.TrySetResult(false);
            var finished = await Task.WhenAny(job.Outcome.Task, Task.Delay(HelperPatience));
            bool? result = finished == job.Outcome.Task ? job.Outcome.Task.Result : null;
            Trace($"helper browser: {url} {(result == true ? "is a file" : result == false ? "is a page" : "did not answer")}");
            return result;
        }
        catch (Exception error)
        {
            Trace($"helper browser: {url} failed: {error.Message}");
            return false;
        }
        finally
        {
            helperJob = null;
            if (browser is not null) _ = CloseBrowserWhenDoneAsync(browser, job.Download);
        }
    }

    private static async Task CloseBrowserWhenDoneAsync(IChromiumBrowser browser, WebView2Download? download)
    {
        try
        {
            while (download is not null &&
                   download.State is ChromiumDownloadState.InProgress or ChromiumDownloadState.Paused or ChromiumDownloadState.AwaitingVerdict)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception)
        {
        }
        Safely(browser.Close);
        if (browser is Mosaic.App.Chromium.WebView2Browser { View: var view }) Safely(() => (view.Parent as Microsoft.UI.Xaml.Controls.Panel)?.Children.Remove(view));
    }

    private async Task CloseWhenDoneAsync(CoreWebView2Controller controller, WebView2Download? download)
    {
        try
        {
            while (download is not null &&
                   download.State is ChromiumDownloadState.InProgress or ChromiumDownloadState.Paused or ChromiumDownloadState.AwaitingVerdict)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception)
        {
            // The operation is gone: so is the reason to keep the helper.
        }
        helpers.Remove(controller);
        Safely(controller.Close);
    }

    private async Task<CoreWebView2Controller?> CreateHelperAsync()
    {
        try
        {
            if (environment is null && environmentSource is not null)
            {
                Trace("helper: asking the Chromium engine for its environment");
                environment = await environmentSource();
            }
            if (environment is null) return null;
            Trace("helper: creating the hidden controller");
            var controller = await environment.CreateCoreWebView2ControllerAsync(
                CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)window));
            controller.IsVisible = false;
            controller.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            controller.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            controller.CoreWebView2.NavigationStarting += (_, args) => Safely(() => Trace($"helper: navigation starting {args.Uri}"));
            controller.CoreWebView2.NavigationCompleted += (sender, args) =>
            {
                Safely(() => Trace($"helper: navigation completed success={args.IsSuccess} status={args.HttpStatusCode} error={args.WebErrorStatus}"));
                // A page that loaded (rather than a file) is not a download. WebView2 can report a navigation that became a download as successful, and
                // DownloadStarting may come just after; only a page that stays a page counts.
                if (!args.IsSuccess || helperJob is not { } job) return;
                Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(
                    _ => job.Outcome.TrySetResult(false), TaskScheduler.FromCurrentSynchronizationContext());
            };
            Attach(controller.CoreWebView2, isHelper: true);
            helpers.Add(controller);
            return controller;
        }
        catch (Exception error)
        {
            Trace($"helper: could not be created: {error}");
            return null;
        }
    }

    private static void Trace(string message) => global::System.Diagnostics.Trace.TraceInformation($"[Downloads] {message}");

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
        foreach (var controller in helpers.ToList()) Safely(controller.Close);
        helpers.Clear();
    }
}

/// <summary><see cref="IChromiumDownload"/> over WebView2's download operation.</summary>
internal sealed class WebView2Download(CoreWebView2DownloadOperation operation, CoreWebView2 webView) : IChromiumDownload
{
    public string Url => operation.Uri;
    public string ResultFilePath => operation.ResultFilePath;
    public string? MimeType => operation.MimeType;
    public long TotalBytes => operation.TotalBytesToReceive is var total && total > 0 ? total : -1;
    public long ReceivedBytes => operation.BytesReceived;
    public bool CanResume => operation.CanResume;

    /// <summary>Being watched for a SmartScreen hold (see <c>WebView2Downloads.WatchForVerdict</c>).</summary>
    internal bool IsWatched { get; set; }

    /// <summary>Fully received but held back: SmartScreen is waiting for the user's decision.</summary>
    internal bool IsHeldBack { get; set; }

    public ChromiumDownloadState State => operation.State switch
    {
        CoreWebView2DownloadState.Completed => ChromiumDownloadState.Completed,
        CoreWebView2DownloadState.InProgress => IsHeldBack ? ChromiumDownloadState.AwaitingVerdict : ChromiumDownloadState.InProgress,
        // Pausing and cancelling are interruptions with a reason, in WebView2.
        _ => operation.InterruptReason switch
        {
            CoreWebView2DownloadInterruptReason.UserPaused => ChromiumDownloadState.Paused,
            CoreWebView2DownloadInterruptReason.UserCanceled => ChromiumDownloadState.Cancelled,
            _ => ChromiumDownloadState.Interrupted,
        },
    };

    /// <summary>WebView2's own download panel, where SmartScreen offers Keep / Delete.</summary>
    public bool Review()
    {
        try
        {
            webView.OpenDefaultDownloadDialog();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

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
        CoreWebView2DownloadInterruptReason.FileMalicious => "Blocked: Windows flagged this file as harmful (Microsoft Defender SmartScreen)",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "Blocked by your organisation's policy",
        CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "Blocked by a virus scan",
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
