using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Core.Tests;

public sealed class MissionTargetTests
{
    // Force 1's unit 30 holds officer 31 of force 3 and serves at facility 10.
    // Both the unit and ruler can move away before force 2 takes that facility.
    private static (WorldState State, SimulationRules Rules) Create(int actorForce)
    {
        static OfficerState Member(int id, int owner, int? place, int? unit = null, OfficerStatus status = OfficerStatus.Serving) =>
            new OfficerState(id, owner, place, new(60, 60, 60, 60), false)
                { UnitId = unit, Status = status, BirthYear = 160 }.WithLoyalty(owner, 90);
        static SettlementState Place(int id, int owner) => new(id, owner, 10000, 100, 100, 70, 500, 100, 1000, 100, 1000)
            { Kind = id == 10 ? SettlementKind.Facility : SettlementKind.City, CorpsId = owner, ConsumesFood = false };
        static UnitState Army(int id, int owner, int actor, int x, int place, MilitaryOrder order) =>
            new(id, owner, new(x, 2), 5000)
            {
                FormationId = 1, CorpsId = owner, ServicePlaceId = place, CommanderId = actor, Morale = 90, Order = order,
                MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(actor, BattleRank.Middle))
            };
        static int X(int place) => place switch { 1 => 2, 2 => 202, 3 => 302, _ => 102 };
        var regions = new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3, [10] = 1 };
        var rules = new SimulationRules
        {
            Personnel = new(regions.Keys.Select(id => new PersonPlace(id, new(X(id), 2))), regions,
                [new(1, 2), new(2, 3), new(3, 1)]),
            Military = new(new(80, 1, Enumerable.Repeat(0, 80).ToImmutableArray(), [new(0, 1, null)],
                [new(1, 10, 0, 100000, 1, new(1, 1), TravelMode.Land)
                    { Positions = FormationTestData.Layout([BattleRank.Middle]), Attack = new(10, true), Combat = new(10, 10, 10, 10, 50) }],
                regions.Keys.Select(p => new BattlefieldPlace(p, new(X(p), 2), new(1, 1))
                    { Combat = new(10, 10, 10, 10, 50) }).ToImmutableArray())
            { RegionIds = Enumerable.Range(0, 80).Select(i => (int?)(i < 18 ? 1 : i < 30 ? 10 : i < 50 ? 2 : 3)).ToImmutableArray() })
        };
        var state = WorldState.Create(new(190, 1, 1), 190,
            [new(1, 100) { LeaderId = 1 }, new(2, 100) { LeaderId = 2 }, new(3, 100) { LeaderId = 3 }],
            [Place(1, 1), Place(2, 2), Place(3, 3), Place(10, 1)],
            [Member(1, 1, 1, status: OfficerStatus.Ruler), Member(2, 2, 2, status: OfficerStatus.Ruler),
             Member(3, 3, 3, status: OfficerStatus.Ruler), Member(11, 1, null, 30), Member(12, 1, 1),
             Member(21, 2, null, 40), Member(31, 3, null, 30, OfficerStatus.Captive).WithLoyalty(1, 255), Member(32, 3, 3)],
            units: [Army(30, 1, 11, 122, 10, new(MilitaryOrderKind.Return, null, 1)),
                Army(40, 2, 21, 147, 2, new(MilitaryOrderKind.AttackSettlement, null, 10))],
            relations: [new(1, 2, 0), new(1, 3, 0), new(2, 3, 0)],
            corps: [new(1, 1, 1, new(100000, 100000)) { IsRoot = true }, new(2, 2, 2, new(100000, 100000)) { IsRoot = true },
                new(3, 3, 3, new(100000, 100000)) { IsRoot = true }],
            controls: [new("player", actorForce, ControllerKind.Player)]);
        return (state, rules);
    }

    private static void CapturePost(WorldMutation world, SimulationRules rules, List<DomainEvent> events)
    {
        world.Replace(world.Units[40] with { Position = new(107, 2) });
        world.Replace(world.Settlements[10] with { Soldiers = 0 });
        BattleAftermath.ResolveSettlementDefeat(world, 10, new(40, false), rules, events);
        Assert.Equal(2, world.Settlements[10].OwnerId);
    }

    public static IEnumerable<object[]> MovingTargets()
    {
        foreach (var strategy in Enum.GetValues<UnitStrategyKind>())
        {
            bool friendly = strategy is UnitStrategyKind.Inspire or UnitStrategyKind.Reinforce;
            yield return [new UnitStrategyCommand(Guid.NewGuid(), friendly ? 1 : 3, 0, friendly ? 12 : 32, strategy, 30)];
        }
        yield return [new GossipCommand(Guid.NewGuid(), 3, 0, 32, 1, 2)];
        yield return [new GiftCommand(Guid.NewGuid(), 3, 0, 32, 1, new(GiftKind.Money, 1000, null))];
        yield return [new RequestAttackCommand(Guid.NewGuid(), 3, 0, 32, 1, 2)];
        yield return [new ReturnPrisonerCommand(Guid.NewGuid(), 3, 0, 32, 1, 31)];
        yield return [new DemandSurrenderCommand(Guid.NewGuid(), 3, 0, 32, 1)];
    }

    [Theory]
    [MemberData(nameof(MovingTargets))]
    public void LosingTheFormerDestinationDoesNotCancelOrRescheduleAMovingTarget(GameCommand command)
    {
        var (state, rules) = Create(command.IssuerId);
        var setup = state.BeginMutation();
        setup.Replace(setup.Officers[1] with { SettlementId = 10 });
        state.Commit(setup);
        var engine = new SimulationEngine(state, rules);
        Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        var world = state.BeginMutation(rules.Abilities);
        var original = Assert.Single(world.Simulation.Tasks);
        Assert.Equal(10, original.Journey!.DestinationPlaceId);
        world.Replace(world.Officers[1] with { SettlementId = 1 });
        world.Replace(world.Units[30] with { Position = new(77, 2) });
        var events = new List<DomainEvent>();
        CapturePost(world, rules, events);
        Assert.DoesNotContain(events.OfType<TaskCancelledEvent>(), e => e.TaskId == original.Id);
        Assert.Contains(original, world.Simulation.Tasks);
        Assert.True(ResolutionPipeline.TaskReferencesValid(world, original));
        Assert.True(rules.FindTask(original.Kind)!.Validate(world, original));
        WorldInvariants.Validate(world);
    }

    [Fact]
    public void LosingTheRequestedAttackSiteInterruptsTheMissionEvenWhenTheEnvoyWentElsewhere()
    {
        var (state, rules) = Create(3);
        var engine = new SimulationEngine(state, rules);
        var command = new RequestAttackCommand(Guid.NewGuid(), 3, 0, 32, 2, 10);
        Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        var world = state.BeginMutation(rules.Abilities);
        Assert.Equal(2, Assert.Single(world.Simulation.Tasks).Journey!.DestinationPlaceId);
        var events = new List<DomainEvent>();
        CapturePost(world, rules, events);
        Assert.Single(events.OfType<TaskCancelledEvent>(), e => e.TaskId == command.CommandId);
        Assert.Equal(PersonnelReturns.Kind, Assert.Single(world.Simulation.Tasks, t => t.OfficerId == 32).Kind);
        WorldInvariants.Validate(world);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void GossipIsInterruptedWhenEitherTargetForceLeaves(int force)
    {
        var (state, rules) = Create(3);
        var engine = new SimulationEngine(state, rules);
        var command = new GossipCommand(Guid.NewGuid(), 3, 0, 32, 1, 2);
        Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        var world = state.BeginMutation(rules.Abilities);
        var events = new List<DomainEvent>();
        ForceTransfer.CancelTasks(world, force, rules, "force-eliminated", events, false);
        Assert.Single(events.OfType<TaskCancelledEvent>(), e => e.TaskId == command.CommandId);
        Assert.Equal(PersonnelReturns.Kind, Assert.Single(world.Simulation.Tasks).Kind);
        WorldInvariants.Validate(world);
    }

    [Fact]
    public void CaptiveNeedsBothFriendlyCustodyAndAFriendlyServicePost()
    {
        var (state, rules) = Create(1);
        var world = state.BeginMutation();
        var captive = world.Officers[31];
        bool Eligible() => PersonnelMissions.Recruitable(world, 1, captive, rules.Personnel);
        Assert.True(Eligible());
        var escort = world.Units[30];
        world.Replace(escort with { ServicePlaceId = null });
        Assert.False(Eligible());
        world.Replace(escort with { ServicePlaceId = 2 });
        Assert.False(Eligible());
        world.Replace(escort with { OwnerId = 2 });
        Assert.False(Eligible());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EscortedCaptiveUsesTheCurrentFriendlyPostForRecruitmentAndReturn(bool unaffiliated)
    {
        var (state, rules) = Create(1);
        var engine = new SimulationEngine(state, rules);
        var command = new RecruitOfficersCommand(Guid.NewGuid(), 1, 0, [12], 31);
        Assert.Contains(31, engine.GetRecruitTargets(1, 12));
        Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        var world = state.BeginMutation(rules.Abilities);
        var task = Assert.Single(world.Simulation.Tasks);
        Assert.Equal(10, task.Journey!.DestinationPlaceId);
        Assert.Equal(new WorldPosition(102, 2), task.Journey.Route.Destination);
        var rule = rules.FindTask(task.Kind)!;
        world.Replace(world.Units[30] with { ServicePlaceId = 2 });
        Assert.False(rule.Validate(world, task));
        world.Replace(world.Units[30] with { ServicePlaceId = 10 });
        var events = new List<DomainEvent>();
        CapturePost(world, rules, events);
        Assert.Equal(1, world.Units[30].ServicePlaceId);
        if (unaffiliated) world.Replace(world.Officers[31] with { OwnerId = null });
        Assert.Contains(task, world.Simulation.Tasks);
        Assert.True(rule.Validate(world, task));
        for (int day = 0; day < 10; day++) events.AddRange(UnitStrategyTests.Day(world, rules));
        Assert.True(Assert.Single(events.OfType<RecruitmentResolvedEvent>()).Success);
        Assert.Equal(1, world.Officers[31].OwnerId);
        Assert.Null(world.Officers[31].UnitId);
        Assert.Equal(11, world.Units[30].CommanderId);
        var returns = events.OfType<TaskStartedEvent>().Select(e => e.Task)
            .Where(t => t.Kind == PersonnelReturns.Kind && t.OfficerId is 12 or 31).ToArray();
        Assert.Equal(new[] { 12, 31 }, returns.Select(t => t.OfficerId).Order());
        Assert.All(returns, t => Assert.Equal(new WorldPosition(2, 2), t.Journey!.Route.Origin));
        WorldInvariants.Validate(world);
    }
}
