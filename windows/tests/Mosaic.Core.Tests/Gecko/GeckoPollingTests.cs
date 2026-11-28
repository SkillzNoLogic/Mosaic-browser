using Mosaic.Core.Gecko;

namespace Mosaic.Core.Tests.Gecko;

/// <summary>How often the agent's state is polled (no Gecko needed).</summary>
public class GeckoPollingTests
{
    private static readonly GeckoSnapshot Idle = new(true, [new GeckoTabState(1, "https://example.com/", "Example", false, false, false, true)], []);
    private static readonly GeckoSnapshot Loading = new(true, [new GeckoTabState(1, "https://example.com/", "", true, false, false, true)], []);
    private static readonly GeckoSnapshot WithEvents = new(true, [], ["focusAddress"]);

    private static GeckoEngine Engine(TimeSpan? activityWindow = null) => new(new GeckoEngineOptions
    {
        ActivityWindow = activityWindow ?? TimeSpan.Zero,
    });

    [Fact]
    public void IdlePagesArePolledSlowly()
    {
        var engine = Engine();
        Assert.Equal(TimeSpan.FromSeconds(1.5), engine.NextPollDelay(Idle));
        Assert.Equal(TimeSpan.FromSeconds(1.5), engine.NextPollDelay(null));
    }

    [Fact]
    public void LoadingPagesAndEventsArePolledFast()
    {
        var engine = Engine();
        Assert.Equal(TimeSpan.FromMilliseconds(200), engine.NextPollDelay(Loading));
        Assert.Equal(TimeSpan.FromMilliseconds(200), engine.NextPollDelay(WithEvents));
    }

    [Fact]
    public void ActivityKeepsPollingFastForAWhile()
    {
        var engine = Engine(TimeSpan.FromMinutes(1));
        engine.NoteActivity();
        Assert.Equal(TimeSpan.FromMilliseconds(200), engine.NextPollDelay(Idle));
    }

    [Fact]
    public void AMinimisedWindowIsPolledRarely()
    {
        var engine = Engine();
        engine.InBackground = true;
        Assert.Equal(TimeSpan.FromSeconds(5), engine.NextPollDelay(Idle));
        // Still fast while something is happening.
        Assert.Equal(TimeSpan.FromMilliseconds(200), engine.NextPollDelay(Loading));
    }

    [Fact]
    public void AShortPollIntervalMeansConstantPolling()
    {
        var engine = new GeckoEngine(new GeckoEngineOptions { PollInterval = TimeSpan.FromMilliseconds(50), ActivityWindow = TimeSpan.Zero });
        Assert.Equal(TimeSpan.FromMilliseconds(50), engine.NextPollDelay(Idle));
    }
}
