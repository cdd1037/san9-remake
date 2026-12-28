using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Core.Tests;

public sealed class UnitLeadershipTests
{
    private static OfficerState Person(int id, int leadership, int? office = null, OfficerStatus status = OfficerStatus.Serving) =>
        new(id, 1, 1, new(50, 50, 50, leadership), false) { OfficeId = office, Status = status };

    private static int[] Ordered(GovernanceRulebook rules, params OfficerState[] people) =>
        rules.OrderCommanders(people, people.ToDictionary(p => p.Id, p => p.BaseAbilities)).Select(p => p.Id).ToArray();

    [Fact]
    public void IdentityPrecedesOfficeAndLeadership()
    {
        var rules = new GovernanceRulebook([new(900, 30000, 10)]);
        Assert.Equal([7, 8, 9], Ordered(rules, Person(9, 100, 900),
            Person(8, 20, status: OfficerStatus.Governor), Person(7, 1, status: OfficerStatus.Ruler)));
    }

    [Fact]
    public void CapacityThenOfficePriorityPrecedeLeadershipWithoutIdentityConstants()
    {
        var rules = new GovernanceRulebook([new(8000, 20000, 1), new(9000, 15000, 50), new(10000, 15000, 80)]);
        Assert.Equal([3, 2, 1], Ordered(rules, Person(1, 100, 9000), Person(2, 20, 10000), Person(3, 1, 8000)));
    }

    [Fact]
    public void MissingOfficeUsesTenAndLowCapacityDoesNotCompareOfficePriority()
    {
        var rules = new GovernanceRulebook([new(9000, 10000, 999), new(8000, 5000, 999)]);
        Assert.Equal([30, 20, 10], Ordered(rules, Person(10, 100, 8000), Person(20, 60, 9000), Person(30, 70)));
    }

    [Fact]
    public void EqualKeysUseIdentityRegardlessOfInputOrder()
    {
        Assert.Equal([10, 50, 90], Ordered(new([]), Person(90, 70), Person(10, 70), Person(50, 70)));
    }

    private static MilitaryRulebook Military() => new(new(4, 2, Enumerable.Repeat(0, 8).ToImmutableArray(),
        [new(0, 1, null)], [new(1, 1, 0, 20000, 3, new(1, 1), TravelMode.Land)
            { Positions = [new(1, BattleRank.Front), new(2, BattleRank.Middle), new(0, BattleRank.Rear)] }],
        [new(1, new(2, 2), new(1, 1))]));

    private static SimulationEngine Deploy(out WorldState world, out GovernanceRulebook governance, params OfficerState[] people)
        => Deploy(out world, out governance, 2000, people);

    private static SimulationEngine Deploy(out WorldState world, out GovernanceRulebook governance, uint soldiers, params OfficerState[] people)
    {
        governance = new([new(9000, 15000, 10), new(8000, 15000, 10)
            { AbilityBonuses = new(0, 0, 0, 20) }]);
        world = WorldState.Create(new(190, 1, 1), 42, [new(1, 100)],
            [new(1, 1, 20000, 100, 100, 80, 100, 0, 100, 0, 100)], people,
            controls: [new("player", 1, ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, null, new(10000, 10000)) { IsRoot = true }]);
        var engine = new SimulationEngine(world, new([new(9000, 0), new(8000, 0)], []), PersonnelRulebook.Empty, TreasureRulebook.Empty, governance, Military());
        Assert.True(engine.Execute(new("player"), new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1,
            people.Select(p => p.Id).ToImmutableArray(), soldiers, 1, new(MilitaryOrderKind.Move, new(17, 7), null))).Submission.Accepted);
        return engine;
    }

    [Fact]
    public void DeploymentUsesCurrentBonusesAndDoesNotReassignFormationSlots()
    {
        var engine = Deploy(out _, out _, Person(90, 70, 9000), Person(10, 60, 8000));
        var unit = Assert.Single(engine.Snapshot.Units);
        Assert.Equal(10, unit.CommanderId);
        Assert.Equal(BattleRank.Front, unit.MemberPositions[90].Rank);
        Assert.Equal(BattleRank.Middle, unit.MemberPositions[10].Rank);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LostCommanderUsesOfficePriorityAndIdentityTieBreakAfterRestore(bool restore)
    {
        var engine = Deploy(out var world, out var governance, Person(70, 95, 9000), Person(90, 60, 9000), Person(10, 60, 9000));
        if (restore) world = WorldState.Restore(engine.CaptureStableState());
        var mutation = world.BeginMutation(new(TreasureRulebook.Empty, governance));
        var unit = Assert.Single(mutation.Units.Values);
        var person = mutation.Officers[70];
        mutation.Replace(person with { UnitId = null, SettlementId = 1 });
        mutation.MaintainLeadership([]);
        Assert.Equal(10, mutation.Units[unit.Id].CommanderId);
        Assert.DoesNotContain(70, mutation.Units[unit.Id].MemberPositions.Keys);
        Assert.Equal(unit.MemberPositions[90], mutation.Units[unit.Id].MemberPositions[90]);
        Assert.Equal(unit.MemberPositions[10], mutation.Units[unit.Id].MemberPositions[10]);
        world.Commit(mutation);
    }

    [Fact]
    public void TransferringLeadershipTreasureBetweenUnitsReselectsBothCommandersInOrderAfterRestore()
    {
        var treasures = new TreasureRulebook([new(1, new(0, 0, 0, 30), 0)]);
        var abilities = new OfficerAbilityRules(treasures, new([]));
        var world = WorldState.Create(new(190, 1, 1), 42, [new(1, 100)],
            [new(1, 1, 20000, 100, 100, 80, 100, 0, 100, 0, 100)],
            [Person(11, 60), Person(12, 80), Person(21, 60), Person(22, 80)],
            corps: [new(1, 1, null, new(10000, 10000)) { IsRoot = true }],
            treasures: [new(1, new OfficerTreasurePlacement(21))], controls: [new("player", 1, ControllerKind.Player)]);
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, PersonnelRulebook.Empty, treasures, military: Military());
        ImmutableArray<int>[] units = [[11, 12], [21, 22]];
        foreach (var members in units)
            Assert.True(engine.Execute(new("player"), new DeployUnitCommand(Guid.NewGuid(), 1, engine.NextCommandSequence,
                1, members, 1000, 1, new(MilitaryOrderKind.Move, new(17, 7), null))).Submission.Accepted);
        var before = engine.CaptureStableState();
        Assert.Equal(new int?[] { 12, 21 }, before.Units.Select(u => u.CommanderId));
        var restored = WorldState.Restore(before);

        List<DomainEvent> Transfer(WorldState state)
        {
            var mutation = state.BeginMutation(abilities);
            List<DomainEvent> events = [];
            PersonnelTreasures.Transfer(mutation, mutation.Treasures[1], 11, 1, "transfer", events);
            mutation.MaintainLeadership(events);
            state.Commit(mutation);
            return events;
        }

        var events = Transfer(world);
        EventAssert.Equal(events, Transfer(restored));
        StateAssert.Equal(world.CreateSnapshot(), restored.CreateSnapshot());
        Assert.Equal(new int?[] { 11, 22 }, world.CreateSnapshot().Units.Select(u => u.CommanderId));
        Assert.Equal([(before.Units[0].Id, 12, 11), (before.Units[1].Id, 21, 22)],
            events.OfType<UnitCommanderChangedEvent>().Select(e => (e.Unit.Id, e.PreviousId, e.OfficerId)).ToArray());
    }

    [Fact]
    public void SuccessionReadsCurrentOfficeInsteadOfPersistingAStaleRanking()
    {
        Deploy(out var world, out var governance, Person(70, 95, 9000), Person(90, 90), Person(10, 20, 9000));
        var mutation = world.BeginMutation(new(TreasureRulebook.Empty, governance));
        var unit = Assert.Single(mutation.Units.Values);
        mutation.Replace(mutation.Officers[70] with { UnitId = null, SettlementId = 1 });
        mutation.Replace(mutation.Officers[90] with { OfficeId = 8000 });
        mutation.MaintainLeadership([]);
        Assert.Equal(90, mutation.Units[unit.Id].CommanderId);
        world.Commit(mutation);
    }
    [Fact]
    public void DeployedOfficeChangesRequireCapacityOnlyAfterTheEntireHandover()
    {
        var engine = Deploy(out _, out _, 12000, Person(90, 90, 9000), Person(10, 20));
        var before = engine.Snapshot;
        var remove = new AssignOfficesCommand(Guid.NewGuid(), 1, before.Simulation.NextSequence, [new(90, null)]);
        Assert.Equal(CommandRejection.UnitOverCapacity, engine.GetPreparationEligibility(new("player"), remove));
        Assert.Equal(CommandRejection.UnitOverCapacity, engine.Execute(new("player"), remove).Submission.Rejection);
        StateAssert.Equal(before, engine.Snapshot);

        var handover = remove with { Assignments = [new(90, null), new(10, 9000)] };
        Assert.True(engine.Execute(new("player"), handover).Submission.Accepted);
        Assert.Equal(Assert.Single(before.Units) with { CommanderId = 10 }, Assert.Single(engine.Snapshot.Units));
        Assert.True(engine.Execute(new("player"), new RewardOfficerCommand(Guid.NewGuid(), 1,
            engine.Snapshot.Simulation.NextSequence, 10)).Submission.Accepted);
        Assert.NotNull(WorldState.Restore(engine.CaptureStableState()));
    }

    [Fact]
    public void OfficePromotionReselectsAUnitCommanderWithoutChangingFormationRanks()
    {
        var engine = Deploy(out _, out _, Person(90, 90), Person(10, 20));
        var before = Assert.Single(engine.Snapshot.Units);
        Assert.Equal(90, before.CommanderId);
        var result = engine.Execute(new("player"), new AssignOfficesCommand(Guid.NewGuid(), 1,
            engine.Snapshot.Simulation.NextSequence, [new(10, 9000)]));
        Assert.True(result.Submission.Accepted);
        var after = Assert.Single(engine.Snapshot.Units);
        Assert.Equal(10, after.CommanderId);
        Assert.Equal(before.MemberPositions, after.MemberPositions);
    }
}
