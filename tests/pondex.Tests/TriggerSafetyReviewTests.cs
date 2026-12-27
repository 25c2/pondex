using pondex.Project;
using pondex.Trigger;

namespace pondex.Tests;

public sealed class TriggerSafetyReviewTests
{
    private static readonly string[] DispatchOperations = ["suspend", "project", "reset"];
    private static readonly DateTimeOffset Noon = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ClockBoundary_PreservesSubMillisecondPrecision()
    {
        var engine = new TriggerEngine();
        engine.SetTriggers([new TriggerDefinition { TriggerType = TriggerType.ClockTime,
            Parameters = new TriggerParameters { ClockTime = new TimeOnly(12, 0).Add(TimeSpan.FromTicks(1)) } }]);
        Assert.Empty(engine.Tick(Noon.AddTicks(-1), TimeSpan.Zero));
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero));
        Assert.Single(engine.Tick(Noon.AddTicks(1), TimeSpan.Zero));
        Assert.Empty(engine.Tick(Noon.AddTicks(2), TimeSpan.Zero));
    }

    [Theory]
    [InlineData(20.999, 1)]
    [InlineData(21, 0)]
    [InlineData(21.001, 0)]
    public void Resume_ConsumesPastAndBoundaryConditionsButKeepsFuture(double resumedAt, int expectedFuture)
    {
        var engine = new TriggerEngine();
        var past = StopwatchTrigger(10);
        var future = StopwatchTrigger(21);
        var clock = new TriggerDefinition
        {
            TriggerType = TriggerType.ClockTime,
            Parameters = new TriggerParameters { ClockTime = new TimeOnly(12, 0, 21) }
        };
        engine.SetTriggers([past, future, clock]);
        engine.Tick(Noon, TimeSpan.Zero);
        Assert.Equal(past, Assert.Single(engine.Tick(Noon.AddSeconds(10), TimeSpan.FromSeconds(10))));
        engine.Suspend();
        Assert.Empty(engine.Tick(Noon.AddSeconds(20), TimeSpan.FromSeconds(20)));
        engine.Resume(Noon.AddSeconds(resumedAt), TimeSpan.FromSeconds(resumedAt), true);
        var fired = engine.Tick(Noon.AddSeconds(22), TimeSpan.FromSeconds(22));
        Assert.Equal(expectedFuture * 2, fired.Count);
        Assert.DoesNotContain(past, fired);
        Assert.Empty(engine.Tick(Noon.AddSeconds(23), TimeSpan.FromSeconds(23)));
        engine.ResetStopwatch();
        Assert.Equal(past, Assert.Single(engine.Tick(Noon.AddSeconds(24), TimeSpan.FromSeconds(10))));
    }

    [Fact]
    public void Zero_FiresOnlyOnStartAfterResetAndNeverOnEmergencyResume()
    {
        var engine = new TriggerEngine();
        engine.SetTriggers([StopwatchTrigger(0)]);
        engine.Suspend();
        engine.Resume(Noon, TimeSpan.Zero, false);
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero, false));
        Assert.Single(engine.Tick(Noon, TimeSpan.Zero, true));
        engine.Suspend();
        engine.Resume(Noon, TimeSpan.Zero, false);
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero, false));
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero, true));
        engine.ResetStopwatch();
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero, false));
        Assert.Single(engine.Tick(Noon, TimeSpan.Zero, true));
    }

    [Theory]
    [InlineData(TriggerType.SoundEnded)]
    [InlineData(TriggerType.SoundElapsed)]
    public void SoundNotifications_RequireFreshStartAfterEmergency(TriggerType type)
    {
        var time = new ManualTime();
        var engine = new TriggerEngine(time);
        var source = Guid.NewGuid();
        engine.SetTriggers([new TriggerDefinition { TriggerType = type,
            Parameters = new TriggerParameters { SourceSoundId = source, Elapsed = TimeSpan.Zero } }]);
        engine.OnSoundStarted(source);
        engine.OnSoundEnded(source, true);
        engine.Suspend();
        engine.OnSoundStarted(source);
        engine.OnSoundEnded(source, true);
        engine.Resume(Noon, TimeSpan.Zero, false);
        engine.OnSoundEnded(source, true); // A late completion from before suspension.
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero, false));
        engine.OnSoundStarted(source);
        if (type == TriggerType.SoundEnded) { engine.OnSoundEnded(source, true); }
        Assert.Single(engine.Tick(Noon, TimeSpan.Zero, false));
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero, false));
    }

    [Theory]
    [InlineData("condition")]
    [InlineData("target")]
    [InlineData("disable-enable")]
    public void EditedSoundEnd_IgnoresOldCompletionWithoutDroppingUnchangedTrigger(string change)
    {
        var engine = new TriggerEngine();
        var source = Guid.NewGuid();
        var modified = new TriggerDefinition
        {
            TriggerType = change == "condition" ? TriggerType.SoundElapsed : TriggerType.SoundEnded,
            TargetSoundId = Guid.NewGuid(),
            Parameters = new TriggerParameters { SourceSoundId = source, Elapsed = TimeSpan.Zero }
        };
        var unchanged = new TriggerDefinition
        {
            TriggerType = TriggerType.SoundEnded,
            TargetSoundId = Guid.NewGuid(),
            Parameters = new TriggerParameters { SourceSoundId = source }
        };
        TriggerDefinition[] definitions = [modified, unchanged];
        engine.SetTriggers(definitions);
        engine.OnSoundStarted(source);
        engine.OnSoundEnded(source, true);
        if (change == "condition") { modified.TriggerType = TriggerType.SoundEnded; }
        if (change == "target") { modified.TargetSoundId = Guid.NewGuid(); }
        if (change == "disable-enable")
        {
            modified.Enabled = false;
            engine.SetTriggers(definitions, preserveRuntimeState: true);
            modified.Enabled = true;
        }
        engine.SetTriggers(definitions, preserveRuntimeState: true);
        engine.SetTriggers(definitions, preserveRuntimeState: true);
        engine.OnSoundStarted(source);
        engine.OnSoundEnded(source, true);
        var fired = engine.Tick(Noon, TimeSpan.Zero);
        Assert.Single(fired, trigger => trigger.Id == modified.Id);
        Assert.Equal(2, fired.Count(trigger => trigger.Id == unchanged.Id));
        Assert.Empty(engine.Tick(Noon.AddSeconds(1), TimeSpan.Zero));
    }

    [Theory]
    [InlineData("target")]
    [InlineData("group")]
    [InlineData("action")]
    public void EditedElapsed_SkipsOldCompletionOnlyForChangedBinding(string edit)
    {
        var engine = new TriggerEngine(new ManualTime());
        var source = Guid.NewGuid();
        TriggerDefinition Create() => new()
        {
            TriggerType = TriggerType.SoundElapsed,
            Parameters = new TriggerParameters { SourceSoundId = source, Elapsed = TimeSpan.Zero },
            TargetSoundId = edit == "group" ? Guid.Empty : Guid.NewGuid(),
            TargetGroup = edit == "group" ? "A" : string.Empty
        };
        var changed = Create();
        var memoOnly = Create();
        var untouched = Create();
        TriggerDefinition[] triggers = [changed, memoOnly, untouched];
        engine.SetTriggers(triggers);
        engine.OnSoundStarted(source);
        engine.OnSoundEnded(source, true);
        if (edit == "target") { changed.TargetSoundId = Guid.NewGuid(); }
        if (edit == "group") { changed.TargetGroup = "B"; }
        if (edit == "action") { changed.Action = TriggerAction.Stop; }
        memoOnly.Memo = "updated";
        engine.SetTriggers(triggers, preserveRuntimeState: true);
        Assert.Equal([memoOnly, untouched], engine.Tick(Noon, TimeSpan.Zero));
        engine.OnSoundStarted(source);
        engine.OnSoundEnded(source, true);
        Assert.Equal(triggers, engine.Tick(Noon, TimeSpan.Zero));
        Assert.Empty(engine.Tick(Noon, TimeSpan.Zero));
    }

    public static IEnumerable<object[]> DispatchCases() =>
        from operation in DispatchOperations
        from kind in Enum.GetValues<TriggerType>()
        select new object[] { operation, kind };

    [Fact]
    public void EnablePlaybackRejectsSelfAndGroupCycles()
    {
        var source = new SoundDefinition { Group = "A" };
        var other = new SoundDefinition { Group = "B" };
        var rules = new TriggerEnableRules([source, other]);
        var first = new TriggerDefinition
        {
            TriggerType = TriggerType.SoundElapsed,
            TargetSoundId = source.Id,
            Parameters = new TriggerParameters { SourceSoundId = source.Id, Elapsed = TimeSpan.Zero }
        };
        Assert.NotNull(rules.GetProblem(first));
        first.Parameters.Elapsed = TimeSpan.FromSeconds(5);
        Assert.NotNull(rules.GetProblem(first));
        first.TargetSoundId = other.Id;
        var back = new TriggerDefinition
        {
            TriggerType = TriggerType.SoundEnded,
            TargetGroup = "a",
            Parameters = new TriggerParameters { SourceSoundId = other.Id }
        };
        Assert.Null(rules.GetProblem(first));
        Assert.NotNull(rules.GetProblem(back, [first]));
        back.Action = TriggerAction.Stop;
        Assert.Null(rules.GetProblem(back, [first]));
    }

    [Fact]
    public void EditingElapsedRearmsFutureTimeWithoutRearmingOperationOnlyChanges()
    {
        var engine = new TriggerEngine();
        var trigger = new TriggerDefinition
        {
            TriggerType = TriggerType.StopwatchElapsed,
            Parameters = new TriggerParameters { Elapsed = TimeSpan.FromSeconds(1) }
        };
        engine.SetTriggers([trigger]);
        Assert.Single(engine.Tick(Noon.AddSeconds(1), TimeSpan.FromSeconds(1)));
        trigger.Action = TriggerAction.Stop;
        engine.SetTriggers([trigger], preserveRuntimeState: true);
        Assert.Empty(engine.Tick(Noon.AddSeconds(2), TimeSpan.FromSeconds(2)));
        trigger.Parameters.Elapsed = TimeSpan.FromSeconds(3);
        engine.SetTriggers([trigger], preserveRuntimeState: true);
        Assert.Single(engine.Tick(Noon.AddSeconds(3), TimeSpan.FromSeconds(3)));
        trigger.Parameters.Elapsed = TimeSpan.FromSeconds(2);
        engine.SetTriggers([trigger], preserveRuntimeState: true);
        Assert.Empty(engine.Tick(Noon.AddSeconds(4), TimeSpan.FromSeconds(4)));
    }

    [Theory]
    [MemberData(nameof(DispatchCases))]
    public async Task DispatchInvalidatedDuringCallback_DropsRemainingBatchAndMarksOldArgsStale(string operation, TriggerType kind)
    {
        var engine = new TriggerEngine();
        var source = Guid.NewGuid();
        TriggerDefinition Create() => new()
        {
            TriggerType = kind,
            Parameters = new TriggerParameters
            { SourceSoundId = source, Elapsed = TimeSpan.Zero, ClockTime = new TimeOnly(12, 0) }
        };
        engine.SetTriggers([Create(), Create()]);
        Assert.Empty(engine.Tick(Noon.AddSeconds(-1), TimeSpan.Zero, false));
        engine.OnSoundStarted(source);
        engine.OnSoundEnded(Guid.NewGuid(), true);
        if (kind == TriggerType.SoundEnded) { engine.OnSoundEnded(source, true); }
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var notifications = 0;
        TriggerFiredEventArgs? captured = null;
        engine.TriggerFired += (_, args) =>
        {
            Interlocked.Increment(ref notifications);
            captured = args;
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
        };
        var tick = Task.Run(() => engine.Tick(Noon, TimeSpan.Zero));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            if (operation == "suspend") { engine.Suspend(); engine.Resume(Noon, TimeSpan.Zero, true); }
            else if (operation == "project") { engine.SetTriggers([]); }
            else { engine.ResetStopwatch(); }
            Assert.False(captured!.IsCurrent);
        }
        finally { release.Set(); }
        await tick;
        Assert.Equal(1, notifications);
    }

    [Fact]
    public void ProjectReplacement_DoesNotCarryOldLatchesOrSoundNotifications()
    {
        var engine = new TriggerEngine();
        var trigger = StopwatchTrigger(0);
        engine.SetTriggers([trigger]);
        Assert.Single(engine.Tick(Noon, TimeSpan.Zero));
        engine.Suspend();
        engine.SetTriggers([trigger]);
        engine.Resume(Noon, TimeSpan.Zero, false);
        Assert.Single(engine.Tick(Noon, TimeSpan.Zero, true));
    }

    private static TriggerDefinition StopwatchTrigger(double seconds) => new()
    {
        TriggerType = TriggerType.StopwatchElapsed,
        Parameters = new TriggerParameters { Elapsed = TimeSpan.FromSeconds(seconds) }
    };

    private sealed class ManualTime : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => 0;
    }
}
