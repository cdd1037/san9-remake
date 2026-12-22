using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed class UnitGroupCommandTests
{
    private static (ScenarioInitialState Definition, GameSession Session) Create()
    {
        var basis = G01ScenarioTests.Fixture();
        var definition = basis with
        {
            Settlements = basis.Settlements.Select(s => s with { Soldiers = 3000, X = s.Id == 1 ? 2 : 30, Y = 10 }).ToArray(),
            Military = new(40, 20, Enumerable.Repeat(0, 800).ToImmutableArray().SetItem(15 * 40 + 20, 1), [new(0, 10, null), new(1, null, null)],
                [new(7, 10, 0, 10000, 5, new(1, 1), TravelMode.Land)
                    { Combat = new(10, 10, 10, 10, 50), Attack = new(10, true),
                        Positions = FormationTestData.Layout(Enumerable.Repeat(BattleRank.Middle, 5).ToImmutableArray()) },
                 new(70, 10, 0, 10000, 5, new(1, 1), TravelMode.Land),
                 new(71, 30, 0, 10000, 1, new(1, 1), TravelMode.Land)
                    { Combat = new(9, 9, 10, 7, 50), Attack = new(10, true), Positions = [new(1, BattleRank.Front)] }],
                [new(1, new(12, 52), new(1, 1)) { Combat = new(10, 10, 10, 10, 50), Attack = new(10, false) }, new(2, new(152, 52), new(1, 1)) { Combat = new(10, 10, 10, 10, 50), Attack = new(10, false) }])
                { TransportFormations = new(70, null) },
            Information = basis.Information with { Formations = [new(7, "formation"), new(70, "transport"), new(71, "march")] },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations.Add(AiFormationRole.March, 71) } }
        };
        var initial = GameSession.Start(definition, 42).Capture();
        var world = initial.World with
        {
            Units = [new(10, 1, new(37, 52), 500) { MemberPositions = ImmutableDictionary<int, FormationPosition>.Empty.Add(2, new(0, BattleRank.Middle)), FormationId = 7, CommanderId = 2, Morale = 100, Policies = new(Pursue: true) },
                     new(11, 1, new(52, 52), 500) { MemberPositions = ImmutableDictionary<int, FormationPosition>.Empty.Add(3, new(0, BattleRank.Middle)), FormationId = 7, CommanderId = 3, Morale = 100, Policies = new(AutonomousRetreat: true) }],
            Officers = initial.World.Officers.Select(p => p.Id is 2 or 3 ? p with { UnitId = p.Id + 8, SettlementId = null } : p).ToArray(),
            Simulation = initial.World.Simulation with { NextUnitId = 12 }
        };
        return (definition, GameSession.Restore(definition, initial with { World = world }));
    }

    [Fact]
    public void PreviewDoesNotCommitAndMixedPurposesOnlyExposeCommonCommands()
    {
        var (definition, session) = Create();
        var selection = new UnitGroupSelection(); int changes = 0; selection.Changed += () => changes++;
        selection.Select(session.View, [10], false);
        Assert.Equal(new[] { 11 }, selection.Preview(session.View, [11, 11, 999], false));
        Assert.Equal(new[] { 10, 11 }, selection.Preview(session.View, [11], true));
        Assert.Equal(new[] { 10 }, selection.UnitIds); Assert.Equal(1, changes);
        selection.Select(session.View, [11], true);
        var texts = new TextCatalog(TextCatalog.CurrentSchemaVersion, CommandTextFixture.Entries());
        var menu = MapCommandMenu.Unit(session.View, 10);
        Assert.Equal(new[] { "attack", "march", "retreat" }, menu.Select(e => e.Id));
        Assert.Equal(UnitCommandKind.Retreat, UnitCommandTargets.CommandKind(menu[2].Id));
        Assert.Contains("10 → 7", menu[2].Retreat!.Hint(texts));
        Assert.Equal(menu.Select(e => e.Id), selection.Commands(session.View).Select(e => e.Id));
        var partial = new StrategySnapshot(definition, session.Snapshot with
        { Units = session.Snapshot.Units.Select(u => u.Id == 11 ? u with { FormationId = 71 } : u).ToArray() });
        Assert.DoesNotContain(MapCommandMenu.Unit(partial, 11), e => e.Id == "retreat");
        Assert.Throws<ArgumentException>(() => new UnitCommandTargets(partial, 11, UnitCommandKind.Retreat));
        var retreat = Assert.Single(selection.Commands(partial), e => e.Id == "retreat");
        Assert.Contains("1 队改用march", retreat.Retreat!.Hint(texts));
        var targets = new UnitGroupCommandTargets(partial, [10, 11], UnitCommandKind.Retreat);
        Assert.True(targets.Select(new(1, false)) && targets.BeginPolicies());
        Assert.Equal(new[] { true, false }, targets.CreateCommand(Guid.NewGuid(), 0).Units.Select(u => u.MarchRetreat));
        var mixed = new StrategySnapshot(definition, session.Snapshot with
        { Units = session.Snapshot.Units.Select(u => u.Id == 11 ? u with { FormationId = 70 } : u).ToArray() });
        Assert.Empty(selection.Commands(mixed));
        var invalid = new StrategySnapshot(definition, session.Snapshot with
        { Units = session.Snapshot.Units.Select(u => u.Id == 11 ? u with { Condition = UnitCondition.Confused } : u).ToArray() });
        selection.Refresh(invalid); Assert.Equal(new[] { 10 }, selection.UnitIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarchRetreatIsExplicitAndForecastMatchesTheCommittedFormation(bool group)
    {
        var (definition, session) = Create();
        MilitaryTargets Open(UnitCommandKind kind) => group
            ? new UnitGroupCommandTargets(session.View, [10, 11], kind)
            : new UnitCommandTargets(session.View, 10, kind);
        var march = Open(UnitCommandKind.March);
        Assert.True(march.Select(new(1, false)) && march.BeginPolicies());
        Assert.False(march.MarchRetreat);
        var original = march.EstimateArrival();
        var targets = Open(UnitCommandKind.Retreat);
        Assert.Equal(new MilitaryTarget(1, false), Assert.Single(targets.Candidates).Key);
        Assert.True(targets.Select(new(1, false)));
        var faster = targets.EstimateArrival();
        Assert.True(faster.Days < original.Days);
        Assert.True(targets.BeginPolicies());
        targets.ReturnToTargets();
        Assert.True(targets.MarchRetreat);
        Assert.Equal(faster, targets.EstimateArrival());
        Assert.All(session.Snapshot.Units, u => Assert.Equal(7, u.FormationId));
        Assert.True(targets.BeginPolicies());
        var command = targets.CreateCommand(Guid.NewGuid(), session.Snapshot.Simulation.NextSequence);
        var before = session.Capture();
        var inputs = new CommandLogFixture(session);
        var submitted = inputs.Execute(new("player"), command);
        Assert.True(submitted.Submission.Accepted);
        Assert.Equal(group ? 2 : 1, submitted.Events.OfType<UnitReformedEvent>().Count());
        var forecast = new MilitaryArrivalForecast(session.Snapshot, targets.Rules);
        Assert.Equal(faster, forecast.Estimate(group ? 11 : 10));
        Assert.All(session.Snapshot.Units.Where(u => group || u.Id == 10), u =>
        {
            Assert.Equal(71, u.FormationId);
            Assert.Equal(MilitaryOrderKind.Return, u.Order!.Kind);
            Assert.False(u.AutonomousReturn || u.PursuitResponsePending);
        });
        StateAssert.Equal(session.Capture(), SaveService.Decode(SaveService.Encode(session), definition).Capture());
        string path = Path.Combine(Path.GetTempPath(), $"march-retreat-{Guid.NewGuid():N}.jsonl");
        try
        {
            inputs.Write(path);
            var replay = GameSession.Restore(definition, before);
            Assert.Null(CommandLogService.Replay(path, replay).FirstFailure);
            StateAssert.Equal(session.Capture(), replay.Capture());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SharedTargetHasIndependentRoutesAndOnlyExplicitPolicyFieldsAreOverridden()
    {
        var (definition, session) = Create();
        var targets = new UnitGroupCommandTargets(session.View, [11, 10, 10], UnitCommandKind.Attack);
        Assert.True(targets.Select(new(2, false)), string.Join(",", targets.Candidates.Keys));
        Assert.True(targets.Reachable, targets.Error);
        Assert.Equal(2, targets.Routes.Count);
        Assert.Equal(new MapCell(7, 10), targets.Routes[0][0]);
        Assert.Equal(new MapCell(10, 10), targets.Routes[1][0]);
        var revision = targets.Revision; var routes = targets.Routes;
        Assert.False(targets.SetWaypoint(new(20, 15)));
        Assert.Same(routes, targets.Routes); Assert.Equal(revision, targets.Revision);
        Assert.True(targets.BeginPolicies());
        Assert.False(targets.MarchRetreat);
        targets.SetPolicy(UnitPolicyField.AttackAfterAction, true);
        var command = targets.CreateCommand(Guid.NewGuid(), session.Snapshot.Simulation.NextSequence, true);
        Assert.Equal(new(Pursue: true, AttackAfterAction: true), command.Units[0].Policies);
        Assert.Equal(new(AutonomousRetreat: true, AttackAfterAction: true), command.Units[1].Policies);
        var before = session.Capture();
        var invalid = command with { Units = command.Units.SetItem(1, command.Units[1] with { MarchRetreat = true }) };
        Assert.Equal(CommandRejection.InvalidTask, session.Execute(new("player"), invalid).Submission.Rejection);
        StateAssert.Equal(before, session.Capture());
        var result = session.Execute(new("player"), command);
        Assert.True(result.Submission.Accepted, result.Submission.Rejection.ToString());
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        StateAssert.Equal(session.Capture(), restored.Capture());
        var replay = GameSession.Restore(definition, before);
        var json = System.Text.Json.JsonSerializer.Serialize<GameCommand>(command, CanonicalJson.Options);
        var copy = System.Text.Json.JsonSerializer.Deserialize<GameCommand>(json, CanonicalJson.Options)!;
        var replayed = replay.Execute(new("player"), copy);
        EventAssert.Equal(result.Events, replayed.Events); StateAssert.Equal(session.Capture(), replay.Capture());
        targets.ReturnToTargets();
        targets.BeginPolicies(); targets.SetPolicy(UnitPolicyField.AttackAfterAction, null);
        Assert.False(targets.CreateCommand(Guid.NewGuid(), 0).Units[0].Policies!.AttackAfterAction);
    }
}
