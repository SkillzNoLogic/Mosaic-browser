using Mosaic.Core.Browser;
using Mosaic.Core.WindowsIntegration;

namespace Mosaic.App;

/// <summary>
/// What a launch asks for (the system area's <see cref="ActivationRequest"/>: pages, files,
/// jump-list tasks, notifications), as the single-instance channel carries it: made by a second
/// launch (<see cref="Payload"/>), applied by the running Mosaic (<see cref="Apply"/>), and
/// applied to the first launch's own command line once the window is up (<see cref="ApplyLaunch"/>).
/// </summary>
internal static class Activation
{
    private static ActivationRequest Parse(string[] args) =>
        ActivationRequest.Parse(args, Environment.CommandLine, Environment.CurrentDirectory, File.Exists);

    public static string Payload(string[] args) => Parse(args).ToPayload();

    public static void Apply(string payload, BrowserModel model) => ActivationRequest.FromPayload(payload)?.ApplyTo(model);

    public static void ApplyLaunch(string[] args, BrowserModel model) => Parse(args).ApplyTo(model);
}
