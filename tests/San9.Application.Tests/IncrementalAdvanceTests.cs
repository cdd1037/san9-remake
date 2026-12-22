using San9.Tests;
using San9.Application.AI.Strategy;
using San9.Application.Persistence;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class IncrementalAdvanceTests
{
    private sealed class BoundaryEffects : SimulationRules
    {
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events)
        {
            int value = (world.Clock.Day, stage) switch
            {
                (10, ResolutionStage.DailyCombat) => 111,
                (11, ResolutionStage.UnitAndBuildingEvents) => 222,
                (11, ResolutionStage.XunUpdate) => 333,
                _ => 0
            };
            if (value > 0) world.Replace(world.Settlements[1] with { PublicOrder = value });
        }
    }

    [Fact]
    public void PreparedBoundariesKeepClosingAndOpeningStateIsolatedFromLaterRules()
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190, world => new(world, new BoundaryEffects()));
        Apply(session, new PrepareAdvanceOperation());
        for (int i = 0; i < 9; i++) Apply(session, new AdvanceDayOperation());
        var before = session.Snapshot;
        long sequence = session.NextOperationSequence;
        var pending = session.StartOperation(session.Request(new AdvanceDayOperation()));
        Assert.True(SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromSeconds(10)));
        var transitions = pending.PreparedTransitions;
        Assert.Equal([ResolutionPhase.XunClosing, ResolutionPhase.XunOpening], transitions.Select(t => t.Phase));
        Assert.Equal(111, transitions[0].View.World.Settlements.Single(s => s.Id == 1).PublicOrder);
        Assert.Equal(222, transitions[1].View.World.Settlements.Single(s => s.Id == 1).PublicOrder);
        Assert.Equal(333, pending.PreparedView.World.Settlements.Single(s => s.Id == 1).PublicOrder);
        Assert.True(transitions[0].EventIndex < transitions[1].EventIndex);
        Assert.IsType<StageCompletedEvent>(pending.PreparedEvents[transitions[0].EventIndex - 1]);
        Assert.Equal(ResolutionStage.TerminalCheck,
            Assert.IsType<StageCompletedEvent>(pending.PreparedEvents[transitions[1].EventIndex]).Stage);
        Assert.Same(before, session.Snapshot);
        Assert.Equal(sequence, session.NextOperationSequence);
        Assert.Equal(SessionDisposition.Accepted, pending.Complete().Disposition);
        Assert.Equal(333, session.Snapshot.Settlements.Single(s => s.Id == 1).PublicOrder);
        Assert.Equal(111, transitions[0].View.World.Settlements.Single(s => s.Id == 1).PublicOrder);
        Assert.Equal(222, transitions[1].View.World.Settlements.Single(s => s.Id == 1).PublicOrder);
    }

    private sealed class ChangeHands(bool loseBase) : SimulationRules
    {
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events)
        {
            if (stage != ResolutionStage.DailyCombat) return;
            if (loseBase && world.Clock.Day == 4) world.Replace(world.Settlements[3] with { OwnerId = 2, CorpsId = 2 });
            if (world.Clock.Day == 8) world.Replace(world.Settlements[4] with { OwnerId = 1, CorpsId = 1 });
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BatchKeepsTheSameCampaignHistoryWhenACityFallsAfterItsAttackBase(bool loseBase)
    {
        var basis = G01ScenarioTests.Fixture();
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 3, X = 3, CorpsId = 1 },
                basis.Settlements[1] with { Id = 4, X = 4, CorpsId = 2 }]
        };
        var session = GameSession.Start(content, 190);
        Apply(session, new PrepareAdvanceOperation());
        var start = session.Capture();
        var attack = new Campaign(1, 1, 4, 2, 4, 3, CampaignPhase.Besieging, null, start.World.Clock.DayNumber);
        start = start with { Ai = start.Ai with { Campaigns = [attack] } };
        GameSession Restore() => GameSession.Restore(content, start, world => new(world, new ChangeHands(loseBase)));
        var batch = Restore();
        var daily = Restore();
        var expected = batch.AdvanceXun();
        var background = Restore();
        EventAssert.Equal(expected.Events, Apply(background, new AdvanceOperation()).Events);
        StateAssert.Equal(batch.Capture(), background.Capture());
        List<DomainEvent> events = [];
        for (int i = 0; i < 10; i++) events.AddRange(Apply(daily, new AdvanceDayOperation()).Events);
        EventAssert.Equal(expected.Events, events);
        StateAssert.Equal(batch.Snapshot, daily.Snapshot);
        if (loseBase) Assert.Empty(daily.Ai.Campaigns);
        else
        {
            var secured = Assert.Single(daily.Ai.Campaigns);
            Assert.Equal(CampaignPhase.Securing, secured.Phase);
            Assert.Equal(start.World.Clock.DayNumber, secured.ProgressDay);
        }
        Assert.Equal(daily.Ai.Campaigns.ToArray(), batch.Ai.Campaigns.ToArray());
    }

    private sealed class BlockingRules(Action entered) : SimulationRules
    {
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events) => entered();
    }
    private static SessionResult Apply(GameSession session, SessionOperation operation)
    {
        var pending = session.StartOperation(session.Request(operation));
        Assert.True(SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromSeconds(10)));
        var result = pending.Complete();
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        return result;
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 21)]
    [InlineData(12, 21)]
    public void BackgroundDaysMatchBatchRulesEventsAndRandomStateAndReplay(int month, int day)
    {
        var definition = G01ScenarioTests.Fixture() with { Month = month, Day = day };
        var batch = GameSession.Start(definition, 190);
        var session = GameSession.Start(definition, 190);
        var start = session.Snapshot.Clock;
        var expected = batch.AdvanceXun();
        List<DomainEvent> events = [.. Apply(session, new PrepareAdvanceOperation()).Events];
        Assert.Equal(start, session.Snapshot.Clock);
        Assert.Equal(session.Snapshot.Simulation.Controls.Length, session.Snapshot.Simulation.ActiveControl);
        for (int i = 1; i <= 10; i++)
        {
            var previous = session.Snapshot;
            events.AddRange(Apply(session, new AdvanceDayOperation()).Events);
            Assert.Equal(start.DayNumber + i, session.Snapshot.Clock.DayNumber);
            Assert.Equal(start.DayNumber + i - 1, previous.Clock.DayNumber);
            if (i == 10) continue;
            Assert.Equal(SimulationBoundary.Advancing, session.Snapshot.Simulation.Boundary);
            Assert.Throws<InvalidOperationException>(() => session.Capture());
            Assert.Equal(SessionDisposition.Rejected, session.Apply(session.Request(new AdvanceOperation())).Disposition);
            Assert.Equal(SessionDisposition.Rejected, session.Apply(session.Request(new PrepareAdvanceOperation())).Disposition);
        }
        StateAssert.Equal(batch.Snapshot, session.Snapshot);
        EventAssert.Equal(expected.Events, events);
    }

    [Fact]
    public void WorkerIsIsolatedAndOnlyOwnerPublicationAdvancesSequence()
    {
        int owner = Environment.CurrentManagedThreadId, workerThread = owner;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool block = false;
        var rules = new BlockingRules(() =>
        {
            if (block)
            {
                workerThread = Environment.CurrentManagedThreadId;
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            }
        });
        int factoryCalls = 0;
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190, world =>
        {
            factoryCalls++;
            return new(world, rules);
        });
        var before = session.Snapshot;
        block = true;
        var pending = session.StartOperation(session.Request(new AdvanceOperation()));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.NotEqual(owner, workerThread);
            Assert.False(pending.IsCompleted);
            Assert.Same(before, session.Snapshot);
            Assert.Same(before, session.View.World);
            Assert.Equal(0, session.NextOperationSequence);
            Assert.Throws<InvalidOperationException>(() => session.StartOperation(session.Request(new AdvanceDayOperation())));
            Assert.Equal(SessionRejection.NotStable, session.Apply(session.Request(new AdvanceOperation())).Rejection);
            Assert.Throws<InvalidOperationException>(() => session.Capture());
        }
        finally { release.Set(); }
        Assert.True(SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromSeconds(10)));
        Assert.Same(before, session.Snapshot);
        var preparedView = pending.PreparedView;
        Assert.Equal(SessionDisposition.Accepted, pending.Complete().Disposition);
        Assert.Same(preparedView, session.View);
        Assert.Equal(1, session.NextOperationSequence);
        Assert.Equal(1, factoryCalls);
        Assert.Throws<InvalidOperationException>(() => pending.Complete());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnexpectedCalculationFailurePreservesStateAndAllowsTheNextOperation(bool background)
    {
        bool fail = false;
        var rules = new BlockingRules(() =>
        {
            if (fail) throw new TimeoutException("Injected calculation failure");
        });
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190, world => new(world, rules));
        session.MarkSaved(session.NextOperationSequence);
        var before = session.Capture();
        var request = session.Request(new AdvanceOperation());
        fail = true;
        if (background)
        {
            var pending = session.StartOperation(request);
            Assert.True(SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromSeconds(10)));
            Assert.Throws<TimeoutException>(() => pending.Complete(out _));
        }
        else Assert.Throws<TimeoutException>(() => session.Apply(request));
        Assert.Same(before, session.Capture());
        Assert.False(session.HasUnsavedChanges);
        Assert.Equal(0, session.NextOperationSequence);
        fail = false;
        var result = background ? Apply(session, new AdvanceOperation()) : session.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(1, session.NextOperationSequence);
        Assert.True(session.HasUnsavedChanges);
    }

    private sealed class FailingRules : SimulationRules
    {
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events)
        {
            if (stage == ResolutionStage.DailyCommands && world.Clock.Day == 4)
                throw new InvalidOperationException("day failed");
        }
    }

    [Fact]
    public void FailedBatchDiscardsEarlierDaysAndSessionChanges()
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190, world => new(world, new FailingRules()));
        var before = session.Capture();
        var error = Assert.Throws<InvalidOperationException>(() => session.Apply(session.Request(new AdvanceOperation())));
        Assert.Equal("day failed", error.Message);
        StateAssert.Equal(before, session.Capture());
    }

    [Fact]
    public void FailedDayKeepsLastPublishedDayAndReleasesOperationGuard()
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190, world => new(world, new FailingRules()));
        Apply(session, new PrepareAdvanceOperation());
        for (int i = 0; i < 3; i++) Apply(session, new AdvanceDayOperation());
        var previous = session.Snapshot;
        long sequence = session.NextOperationSequence;
        for (int retry = 0; retry < 2; retry++)
        {
            var pending = session.StartOperation(session.Request(new AdvanceDayOperation()));
            Assert.True(SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromSeconds(10)));
            Assert.Equal("day failed", Assert.Throws<InvalidOperationException>(() => pending.Complete()).Message);
            Assert.Same(previous, session.Snapshot);
            Assert.Equal(sequence, session.NextOperationSequence);
        }
    }
}
