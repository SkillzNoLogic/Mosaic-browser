namespace Mosaic.Core.Browser;

/// <summary>What a Chromium tab reports whenever a navigation starts, finishes or changes its history.</summary>
public readonly record struct ChromiumLoadState(bool IsLoading, bool CanGoBack, bool CanGoForward);

/// <summary>
/// One Chromium tab's browser, as the model sees it. The app implements this around a WebView2
/// control; tests use a fake.
/// </summary>
/// <remarks>
/// All members are called, and all events raised, on the UI thread. No member throws: a browser
/// that cannot work reports it through <see cref="Failed"/>.
/// </remarks>
public interface IChromiumBrowser
{
    /// <summary>
    /// Whether the page is what the content area shows. The model keeps this true for at most one
    /// browser: the selected tab's, and only while none of Mosaic's own views (start page, error
    /// message) occupies the content area. Web content is a native child window that always draws
    /// above WPF content, so it has to be hidden rather than covered.
    /// </summary>
    bool IsShown { get; set; }

    void Load(string url);
    void GoBack();
    void GoForward();
    void Reload();

    /// <summary>
    /// Reloads without any cache (a hard reload): every resource is requested again. Used when
    /// the content blocker's settings change, since a resource served from the browser's memory
    /// cache never reaches the request filter.
    /// </summary>
    void ReloadBypassingCache() => Reload();
    void Stop();

    /// <summary>Gives keyboard focus to the page.</summary>
    void Focus();

    /// <summary>Releases the browser. No events are raised afterwards.</summary>
    void Close();

    event Action<string>? TitleChanged;
    event Action<string>? UrlChanged;
    event Action<ChromiumLoadState>? LoadStateChanged;

    /// <summary>The page asked for a new window (<c>target=_blank</c>, <c>window.open</c>); Mosaic opens a tab instead.</summary>
    event Action<string>? NewTabRequested;

    /// <summary>
    /// The number of requests the content blocker stopped on the current page changed: it went
    /// up by one, or back to zero because a new page began loading.
    /// </summary>
    event Action<int>? BlockedCountChanged;

    /// <summary>
    /// The browser could not be created or its process died. The argument is a user-presentable
    /// reason. The browser is unusable afterwards; the model closes it and shows the reason.
    /// </summary>
    event Action<string>? Failed;

    /// <summary>
    /// A top-level navigation failed (no connection, DNS, certificate, aborted…): the address
    /// and the engine's reason (WebView2's <c>CoreWebView2WebErrorStatus</c> name). The browser
    /// stays usable; Chromium shows its own error page. Not raised for a stop the user asked for.
    /// </summary>
    event Action<string, string>? NavigationFailed { add { } remove { } }
}

/// <summary>The Chromium engine as a whole: whether it can be used, and a factory for tab browsers.</summary>
public interface IChromiumEngine
{
    /// <summary>False when the engine cannot run on this machine (WebView2 Runtime missing).</summary>
    bool IsAvailable { get; }

    /// <summary>User-presentable explanation, with a remedy, when <see cref="IsAvailable"/> is false.</summary>
    string? UnavailableReason { get; }

    /// <summary>Creates a browser and starts loading <paramref name="url"/> in it. Only called while available.</summary>
    IChromiumBrowser CreateBrowser(string url);
}
