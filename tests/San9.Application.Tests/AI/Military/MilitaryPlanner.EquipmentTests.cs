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
    [InlineData(null, true, null, 7003)]
    [InlineData(7001, true, null, 7003)]
    [InlineData(7001, true, 7002, 7002)]
    [InlineData(null, true, 7004, 7004)]
    [InlineData(7001, false, null, null)]
    public void InterceptingAShipChoosesALandAttackOnlyAsAFallback(int? equipped, bool compatible, int? primary, int? expected)
    {
        var basis = WithNavalFormations(Fixture(2));
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(p => p.State.Id == 1 ? p with { State = p.State with
                { LearnedTactics = primary is int id ? [7001, 7003, id] : [7001, 7003], EquippedTacticId = equipped } } : p).ToArray(),
            Military = basis.Military! with
            {
                TerrainIds = basis.Military.TerrainIds.Select((id, i) => i % 20 is >= 5 and <= 12 ? 1 : id).ToImmutableArray(),
                Terrains = [new(0, 1, null), new(1, null, 1) { IsWater = true }],
                Tactics = [new(7001, 0, TacticEffect.Martial, 15, 1, 0, true, false, compatible ? [400] : [500])
                    { TargetTerrain = TacticTargetTerrain.Land },
                    new(7002, 3, TacticEffect.Martial, 1, 1, 0, true, true, [400, 800, 801]),
                    new(7003, 1, TacticEffect.Martial, 30, 1, 0, true, false, compatible ? [400] : [500])
                    { TargetTerrain = TacticTargetTerrain.Land },
                    new(7004, 8, TacticEffect.Heal, 10, 1, 0, true, false, [400, 800, 801])]
            }
        }, w =>
        {
            var world = EnemyArmy(w);
            return world with { Units = [world.Units.Single() with { NavalFormationId = 800 }] };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().Tactics[1]);
    }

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
    [InlineData(TacticEffect.Confusion, "none", 7023)]
    [InlineData(TacticEffect.Confusion, "equipped", 7001)]
    [InlineData(TacticEffect.Confusion, "injured", 7001)]
    [InlineData(TacticEffect.Confusion, "bypass", 7023)]
    [InlineData(TacticEffect.Confusion, "resistant", 7001)]
    [InlineData(TacticEffect.Confusion, "spirits", 7001)]
    [InlineData(TacticEffect.TrapSelection, "none", 7023)]
    [InlineData(TacticEffect.TrapSelection, "equipped", 7001)]
    [InlineData(TacticEffect.Illusion, "equipped", 7023)]
    [InlineData(TacticEffect.Defection, "equipped", 7023)]
    [InlineData(TacticEffect.Taunt, "none", 7023)]
    [InlineData(TacticEffect.Taunt, "spent", 7001)]
    public void InterceptionValuesTheResolvedEffectAndTheActualDefense(TacticEffect effect, string defense, int expected)
    {
        var basis = Fixture(2);
        bool trap = effect == TacticEffect.TrapSelection;
        bool taunt = effect == TacticEffect.Taunt;
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(p => p with { State = p.State with
                { LearnedTactics = p.State.Id == 100 ? [7022] : [7023, 7001] } }).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with
                {
                    Tactics = new(15, 2, [], []), BypassesPassiveCounters = defense == "bypass",
                    ConfusionResistanceChance = defense == "resistant" ? 100 : 0
                }),
                Tactics = [new(7023, taunt ? 8 : 7, effect, trap || taunt ? 0 : 10, 1, 0, true, false, [400]),
                    new(7022, 6, trap ? TacticEffect.CounterTrap : TacticEffect.CounterConfusion, 0, 1, 0, true, false, [400]),
                    new(7001, 0, TacticEffect.Martial, taunt ? 1 : 10, 1, 0, true, false, [400]),
                    new(7024, 7, TacticEffect.Trap, 10, 1, 0, false, false, [400])],
                Elevations = Enumerable.Repeat(0, 60).ToImmutableArray(),
                TrapTerrains = [new(0, 7024, false)]
            }
        }, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Officers = enemy.Officers.Select(p => p.Id == 100 ? p with
                {
                    EquippedTacticId = defense is "equipped" or "injured" or "bypass" ? 7022 : null,
                    Injury = defense == "injured" ? 1 : 0
                } : p).ToArray(),
                Units = [enemy.Units.Single() with { Morale = defense == "spent" ? 1 : 100,
                    Condition = defense == "spirits" ? UnitCondition.HighSpirits : UnitCondition.Normal,
                    ConditionDaysRemaining = defense == "spirits" ? 3 : 0 }]
            };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().Tactics[1]);
    }

    [Theory]
    [InlineData(100, false, 7023)]
    [InlineData(70, false, 7028)]
    [InlineData(70, true, 7023)]
    [InlineData(70, true, 7023, 5)]
    public void InterceptionWeighsInspirationAgainstConfusionAndAMartialPartner(int morale, bool partner, int expected, int cooldown = 0)
    {
        var basis = Fixture(3);
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Morale = morale } : s).ToArray(),
            Officers = basis.Officers.Select(p => p with { State = p.State with
                { TacticCooldown = p.State.Id == 1 ? cooldown : 0,
                    LearnedTactics = p.State.Id == 1 ? partner ? [7001] : [] : [7023, 7028] } }).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with { Tactics = new(15, 2, [], []) }),
                Tactics = [new(7001, 0, TacticEffect.Martial, 10, 1, 0, true, false, [400]),
                    new(7023, 7, TacticEffect.Confusion, 10, 1, 0, true, false, [400]),
                    new(7028, 8, TacticEffect.Inspire, 10, 1, 0, true, false, [400])]
            }
        }, w => EnemyArmy(w));
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().Tactics[2]);
    }

    [Theory]
    [InlineData(0, false, 7001)]
    [InlineData(1000, false, 7002)]
    [InlineData(1000, true, 7001)]
    public void FieldResistanceAffectsTheFinalMartialFamilyUnlessTheFormationIsVulnerable(
        int resistance, bool vulnerable, int expected)
    {
        var basis = Fixture(2);
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(p => p with { State = p.State with
                { LearnedTactics = [7001, 7002] } }).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.SetItem(0, basis.Military.Formations[0] with
                    { Tactics = new(15, 2, [], []), MartialTacticVulnerabilities = vulnerable ? [0] : [] }),
                Tactics = [new(7001, 0, TacticEffect.Martial, 12, 1, 0, true, false, [400]),
                    new(7002, 1, TacticEffect.Martial, 10, 1, 0, true, false, [400])]
            }
        }, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Officers = enemy.Officers.Select(p => p.Id != 100 ? p : p with
                { TacticProficiencies = p.TacticProficiencies.SetItem(0, resistance) }).ToArray() };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().Tactics[1]);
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
            }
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
    [InlineData(AiWork.Attack, false)]
    [InlineData(AiWork.Attack, true)]
    [InlineData(AiWork.FulfillRequest, false)]
    [InlineData(AiWork.FulfillRequest, true)]
    public void DryRoutesUseTheBasicShipRegardlessOfPortIdentity(AiWork work, bool harbor)
    {
        var content = WithNavalFormations(Fixture(), harbor);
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
        Assert.Equal(800, h.SingleDeployment().NavalFormationId);
    }

    [Fact]
    public void LegacySlowTerrainTagsDoNotTurnDryInterceptionsIntoCrossings()
    {
        var basis = WithNavalFormations(Fixture());
        var h = new Harness(basis with { AiPolicy = basis.AiPolicy with
            { Military = basis.AiPolicy.Military with { SlowTerrainIds = [0] } } }, w => EnemyArmy(w));
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        Assert.Equal(800, h.SingleDeployment().NavalFormationId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void SelectedShipReusesRouteAcrossSpeedAndFootprintChanges(int size)
    {
        var basis = WithNavalFormations(Fixture());
        var content = basis with { Military = basis.Military! with
        {
            TerrainIds = Enumerable.Range(0, 60).Select(i => i % 20 is >= 6 and <= 9 ? 1 : 0).ToImmutableArray(),
            Terrains = [new(0, 1, null), new(1, null, 1) { IsWater = true }]
        } };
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
        Assert.Equal(expected.PathSearches, actual.PathSearches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DryHarborDoesNotSuppressMartialFallback(bool harbor)
    {
        var content = Fixture();
        content = content with
        {
            Officers = content.Officers.Select(p => p.State.OwnerId == 1
                ? p with { State = p.State with { LearnedTactics = [7000, 7001] } } : p).ToArray(),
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
        Assert.Equal(7001, command.Tactics[command.OfficerIds[0]]);
    }

    [Fact]
    public void RareTacticsRespectTheTargetAndDoNotDisplaceTheOnlyHealer()
    {
        var content = Fixture();
        int[] ids = [7000, 7001, 7002];
        content = content with
        {
            Officers = content.Officers.Select(p => p.State.OwnerId == 1 ? p with { State = p.State with { LearnedTactics = ids.ToImmutableSortedSet() } } : p).ToArray(),
            Military = content.Military! with { Tactics = new[] { TacticEffect.Sorcery, TacticEffect.Illusion, TacticEffect.Heal }
                .Select((effect, i) => new TacticRule(ids[i], 7, effect, i == 2 ? 19 : 10, 1, 0, true, i == 1, [400])).ToImmutableArray() }
        };
        var draws = new List<int>();
        var h = new Harness(content, draw: maximum => { draws.Add(maximum); return 0; });
        Assert.Equal(1, h.Run(AiWork.Attack).Submitted);
        var command = h.SingleDeployment();
        Assert.Single(command.Tactics.Values, tactic => tactic == 7002);
        Assert.All(command.Tactics.Values, tactic => Assert.True(tactic is 7001 or 7002));
        Assert.Empty(draws);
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
