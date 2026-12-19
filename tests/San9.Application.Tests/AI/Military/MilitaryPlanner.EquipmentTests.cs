using System.Collections.Immutable;
using San9.Application.AI.Military;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class MilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(false, 600)]
    [InlineData(true, 400)]
    public void DormantFacilitiesDoNotTriggerSiegeEquipment(bool dormant, int formation)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[1] with
                { Id = 3, OwnerId = null, X = 7, Soldiers = 0, Morale = 0, Kind = SettlementKind.Facility }).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with
            {
                Formations = content.Military.Formations.Add(content.Military.Formations[0] with
                    { Id = 600, Combat = new(1, 1, 1, 1, 10) }),
                Facilities = [new(700, 1000, 100, new(1, 1), 0, true, true, true, 30000, null, null, null, []),
                    new(701, 1000, 100, new(1, 1), 0, true, true, true, 30000, null, null, null, [])],
                Places = content.Military.Places.Select(p => p with { FacilityTypeId = 701 }).ToImmutableArray()
                    .Add(new(3, new(37, 7), new(1, 1)) { FacilityTypeId = 700 }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 5 ? 1 : i % 20 < 10 ? 3 : 2)).ToImmutableArray()
            },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with
                { RouteObstacleFacilityIds = [700], Formations = content.AiPolicy.Military.Formations.Add(AiFormationRole.Ram, 600) } }
        };
        var h = new Harness(content, w => w with { Settlements = w.Settlements.Select(s => s.Id == 3 ? s with { IsDormant = dormant } : s).ToArray() });
        Assert.Equal(1, h.Run(AiWork.Attack).Submitted);
        Assert.Equal(formation, h.SingleDeployment().FormationId);
    }

    [Theory]
    [InlineData(true, 700, 1)]
    [InlineData(false, 400, 0)]
    public void ExistingSiegeFormationIdentityDoesNotDependOnTheNewTeamsAvailableFormations(bool catapultAvailable, int formation, int draws)
    {
        var content = Fixture();
        var basis = content.Military!.Formations[0];
        content = content with
        {
            Military = content.Military with { Formations = content.Military.Formations
                .Add(basis with { Id = 600, IsCommon = false })
                .Add(basis with { Id = 700, IsCommon = catapultAvailable, Combat = new(1, 1, 1, 1, 10) }) },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with
                { Formations = content.AiPolicy.Military.Formations.Add(AiFormationRole.Ram, 600)
                    .Add(AiFormationRole.Catapult, 700) } }
        };
        int probabilityDraws = 0;
        var h = new Harness(content, w => w with { Simulation = w.Simulation with { NextUnitId = 901 },
            Units = w.Units.Append(new UnitState(900, 2, new(62, 7), 1000)
            { FormationId = 600, ServicePlaceId = 2, Order = new(MilitaryOrderKind.AttackSettlement, null, 2) }).ToImmutableArray() },
            maximum => { if (maximum == 100) probabilityDraws++; return 0; });
        Assert.Equal(1, h.Run(AiWork.Attack).Submitted);
        Assert.Equal(formation, h.SingleDeployment().FormationId);
        // Member selection also draws; isolate the extra siege probability through an otherwise identical world.
        int baselineDraws = 0;
        var baseline = new Harness(content, draw: maximum => { if (maximum == 100) baselineDraws++; return 0; });
        Assert.Equal(1, baseline.Run(AiWork.Attack).Submitted);
        Assert.Equal(draws, probabilityDraws - baselineDraws);
    }

    [Theory]
    [InlineData(TacticEffect.CounterTrap, TacticEffect.TrapSelection)]
    [InlineData(TacticEffect.CounterConfusion, TacticEffect.Confusion)]
    public void DeploymentReadsEquippedEnemyTacticsRegardlessOfDisplay(TacticEffect counter, TacticEffect threat)
    {
        var content = Fixture();
        content = content with
        {
            Officers = content.Officers.Select(p => p with { State = p.State with
                { LearnedTactics = p.State.OwnerId == 1 ? [7000, 7001] : [7002] } }).ToArray(),
            Military = content.Military! with
            {
                Tactics = [new(7000, 6, counter, 1, 1, 0, true, false, [400]),
                    new(7001, 2, TacticEffect.Martial, 20, 1, 0, true, false, [400]),
                    new(7002, 6, threat, 1, 1, 0, true, false, [400])],
                Elevations = Enumerable.Repeat(0, 60).ToImmutableArray(),
                TrapTerrains = [new(0, null, false)]
            },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with { SlowTerrainIds = [0] } }
        };
        var draws = new List<int>[2] { [], [] };
        var hosts = new[] { true, false }.Select((visible, index) => new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Officers = enemy.Officers.Select(p => p.Id == 100 ? p with { EquippedTacticId = 7002 } : p).ToImmutableArray(),
                Simulation = enemy.Simulation with { OtherForceTacticsVisible = visible }
            };
        }, maximum => { draws[index].Add(maximum); return 0; })).ToArray();
        foreach (var h in hosts)
        {
            Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
            var command = h.SingleDeployment();
            Assert.Contains(7000, command.Tactics.Values);
        }
        Assert.Equal(draws[0], draws[1]);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(hosts[0].Commands), System.Text.Json.JsonSerializer.Serialize(hosts[1].Commands));
        var world = hosts[1].Engine.Snapshot;
        StateAssert.Equal(hosts[0].Engine.Snapshot, world with
            { Simulation = world.Simulation with { OtherForceTacticsVisible = true } });
    }

    [Theory]
    [InlineData(AiWork.Attack, false, false, 800)]
    [InlineData(AiWork.Attack, false, true, 800)]
    [InlineData(AiWork.Attack, true, false, 800)]
    [InlineData(AiWork.Attack, true, true, 801)]
    [InlineData(AiWork.FulfillRequest, false, false, 800)]
    [InlineData(AiWork.FulfillRequest, false, true, 800)]
    [InlineData(AiWork.FulfillRequest, true, false, 800)]
    [InlineData(AiWork.FulfillRequest, true, true, 801)]
    public void AttackSelectsAdvancedShipsOnlyForSlowHarborRoutes(AiWork work, bool slow, bool harbor, int naval)
    {
        var content = WithNavalFormations(Fixture(), slow, harbor);
        if (work == AiWork.FulfillRequest)
            content = content with
            {
                Forces = content.Forces.Append(new(3, "requester", 3, 50) { LeaderId = 101 }).ToArray(),
                Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 3, OwnerId = 3, X = 17 }],
                Officers = [.. content.Officers, new("requester", new(101, 3, 3, new(30, 30, 30, 30), false) { Status = OfficerStatus.Ruler })],
                RegionCityIds = new(content.RegionCityIds) { [3] = 3 },
                RegionNameKeys = new(content.RegionNameKeys) { [3] = "requester" },
                Information = content.Information with
                    { Corps = content.Information.Corps.Append(new(3, 3, 101, new(1000, 1000)) { IsRoot = true }).ToArray() },
                Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(87, 7), new(1, 1)) { FacilityTypeId = 701 }) }
            };
        var h = new Harness(content, w => work == AiWork.FulfillRequest ? w with
            { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)] } } : w);
        Assert.Equal(1, h.Run(work, 1).Submitted);
        Assert.Equal(naval, h.SingleDeployment().NavalFormationId);
    }

    [Theory]
    [InlineData(false, 800)]
    [InlineData(true, 801)]
    public void DefensiveDeploymentKeepsItsIndependentSlowRouteShipSelection(bool slow, int naval)
    {
        var content = WithNavalFormations(Fixture(), slow);
        var h = new Harness(content, w => EnemyArmy(w));
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(naval, h.SingleDeployment().NavalFormationId);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public void SelectedShipRechecksConnectivityOnlyWhenItsPassageConditionsChange(int size, int additionalSearches)
    {
        var content = WithNavalFormations(Fixture(), slow: true, harbor: true);
        var baseline = new Harness(content with { AiPolicy = content.AiPolicy with
            { Military = content.AiPolicy.Military with { NavalPriority = [800] } } });
        var expected = baseline.Run(AiWork.Attack, 1);
        Assert.Equal(1, expected.Submitted);
        content = content with { Military = content.Military! with
            { Formations = content.Military.Formations.Select(f => f.Id == 801
                ? f with { Footprint = new(size, size), MovementBudget = 20 } : f).ToImmutableArray() } };
        var selected = new Harness(content);
        var actual = selected.Run(AiWork.Attack, 1);
        Assert.Equal(1, actual.Submitted);
        Assert.Equal(801, selected.SingleDeployment().NavalFormationId);
        Assert.Equal(expected.PathSearches + additionalSearches, actual.PathSearches);
    }

    [Theory]
    [InlineData(false, 7001)]
    [InlineData(true, 7000)]
    public void SlowAttackUsesSpecialTacticPriorityOnlyAgainstHarbors(bool harbor, int tactic)
    {
        var content = Fixture();
        content = content with
        {
            Officers = content.Officers.Select(p => p.State.OwnerId == 1
                ? p with { State = p.State with { LearnedTactics = [7000, 7001] } } : p).ToArray(),
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with { SlowTerrainIds = [0] } },
            Military = content.Military! with
            {
                Tactics = [new(7000, 6, TacticEffect.CounterTrap, 1, 1, 0, true, false, [400]),
                    new(7001, 2, TacticEffect.Martial, 20, 1, 0, true, false, [400])],
                Facilities = [new(700, 1000, 100, new(1, 1), 0, true, true, true, 30000, null, null, null, []) { IsHarbor = harbor }],
                Places = content.Military.Places.Select(p => p with { FacilityTypeId = 700 }).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(tactic, command.Tactics[command.OfficerIds[0]]);
    }

    [Fact]
    public void RareAttackTacticsDrawOnlyFromTheirOwnSubsetAfterAffinityDraws()
    {
        var content = Fixture();
        int[] ids = [7000, 7001, 7002];
        content = content with
        {
            Officers = content.Officers.Select(p => p.State.OwnerId == 1 ? p with { State = p.State with { LearnedTactics = ids.ToImmutableSortedSet() } } : p).ToArray(),
            Military = content.Military! with { Tactics = new[] { TacticEffect.Sorcery, TacticEffect.Illusion, TacticEffect.Heal }
                .Select((effect, i) => new TacticRule(ids[i], 7, effect, 1, 1, 0, true, false, [400])).ToImmutableArray() }
        };
        var draws = new List<int>();
        var h = new Harness(content, draw: maximum => { draws.Add(maximum); return 0; });
        Assert.Equal(1, h.Run(AiWork.Attack).Submitted);
        var command = h.SingleDeployment();
        Assert.All(command.Tactics.Values, tactic => Assert.Equal(7000, tactic));
        Assert.Equal(new[] { 100, 100, 100, 100, 3, 3, 3, 3, 3 }, draws);
    }

    [Theory]
    [InlineData(false, 600, false)]
    [InlineData(true, 599, false)]
    [InlineData(true, 600, true)]
    public void BarbarianFormationBranchRequiresItsOwnAvailableAndAffordableFormation(bool available, uint money, bool expected)
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { IsBarbarian = true,
                FormationGrants = available ? [new(400, FormationGrantCondition.Barbarian)] : [] } : f).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(money, 100000) } : c).ToArray() },
            Military = content.Military! with { Formations = content.Military.Formations.Select(f => f.Id == 400
                ? f with { IsCommon = !available, DeploymentCost = 600 } : f).ToImmutableArray() }
        };
        var h = new Harness(content, w => BarbarianSource(PlayerOpponent(w)));
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Attack).Submitted);
        if (expected) Assert.Equal(new UnitPolicies(true, true, true, false), h.SingleDeployment().Policies);
    }
}
