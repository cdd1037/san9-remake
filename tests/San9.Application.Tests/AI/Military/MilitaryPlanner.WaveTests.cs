using System.Collections.Immutable;
using System.Security.Cryptography;
using San9.Application.AI;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Application.Diagnostics;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(10000, 20, 1, 20000)]
    [InlineData(60000, 20, 9, 100000)]
    [InlineData(120000, 5, 0, 0)]
    [InlineData(120000, 6, 0, 0)]
    [InlineData(120000, 7, 7, 80000)]
    [InlineData(120000, 20, 18, 190000)]
    public void OrdinaryWavesScaleWithDemandAndRemainingOrders(int defenders, int orders, int teams, int soldiers)
    {
        var basis = WaveFixture(24, (uint)defenders);
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s with
                { Soldiers = s.Id == 1 ? 200000u : s.Soldiers, SoldierCapacity = 300000 }).ToArray()
        });
        var attack = h.Run(AiWork.Attack, orders);
        Assert.Equal(teams, attack.Submitted);
        var columns = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(soldiers, columns.Sum(c => (long)c.Soldiers));
        var people = columns.SelectMany(c => c.OfficerIds).ToArray();
        Assert.Equal(people.Length, people.Distinct().Count());
        Assert.True(people.Length < 24);
        if (teams >= 8)
        {
            Assert.Equal(23, people.Length);
            Assert.Equal(Enumerable.Range(1, teams), columns.Select(c => c.OfficerIds[0]));
            Assert.True(columns.Max(c => c.OfficerIds.Length) - columns.Min(c => c.OfficerIds.Length) <= 1);
        }
    }

    [Fact]
    public void AFormationLimitAppliesToEachCommanderBeforeCountingTheNextColumn()
    {
        var basis = WaveFixture(12, 60000);
        var h = new Harness(basis with
        {
            Military = basis.Military! with { Formations = basis.Military.Formations
                .Select(f => f with { SoldierCapacity = 10000 }).ToImmutableArray() }
        });
        Assert.Equal(8, h.Run(AiWork.Attack).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(10000u, c.Soldiers));
    }

    [Theory]
    [InlineData(40000u, 0, false, 0)]
    [InlineData(40000u, 3, true, 0)]
    [InlineData(20000u, 3, true, 0)]
    [InlineData(19999u, 3, true, 1)]
    [InlineData(19000u, 0, false, 1)]
    [InlineData(19000u, 3, false, 0)]
    public void TheRulerAndActualCommanderCapacityDetermineTheRiskOfASingleSortie(
        uint defenders, int personality, bool aggressive, int expected)
    {
        var h = new Harness(WaveFixture(2, defenders, personality, aggressive));
        var result = h.Run(AiWork.Attack);
        Assert.Equal(expected, result.Submitted);
        if (expected == 0)
        {
            Assert.Equal(0, result.PathSearches);
            Assert.Equal(0, result.Attempts);
            Assert.Empty(h.Commands);
        }
    }

    [Theory]
    // Three paid officers need 27 in the treasury until the next revenue.
    [InlineData(500u, 0)]
    [InlineData(600u, 0)]
    [InlineData(627u, 2)]
    [InlineData(900u, 2)]
    [InlineData(927u, 3)]
    public void TheWholeWaveReservesMoneyAndCommandersBeforeLaunching(uint money, int expected)
    {
        // Three commanders can lead 40000, but a single sortie cannot break this garrison.
        var basis = WaveFixture(4, 36000);
        var content = basis with
        {
            Military = basis.Military! with { Formations = basis.Military.Formations
                .Select(f => f.Id == 400 ? f with { DeploymentCost = 300 } : f).ToImmutableArray() },
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c with
                { Treasury = new(money, 100000) }).ToArray() }
        };
        var h = new Harness(content);
        var before = h.Engine.Snapshot;
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
        if (expected == 0)
        {
            StateAssert.Equal(before, h.Engine.Snapshot);
            return;
        }
        var units = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(expected, units.Length);
        Assert.All(units, u => Assert.Single(u.OfficerIds));
        Assert.Equal(expected, units.SelectMany(u => u.OfficerIds).Distinct().Count());
        Assert.Equal(money - expected * 300, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        Assert.Equal(90000 - units.Sum(u => (long)u.Soldiers), h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(true, 11, 2, 20000u, true)]
    [InlineData(false, 14, 1, 20000u, true)]
    [InlineData(true, 17, 1, 20000u, false)]
    [InlineData(true, 17, 1, 10000u, false)]
    [InlineData(true, 12, 1, 10000u, true)]
    public void ExtraTravelIsAnOpportunityCostInsteadOfAHardDeadline(bool facility, int x,
        int speed, uint defenders, bool expected)
    {
        var basis = WithNavalFormations(WaveFixture(3, defenders), harbor: facility);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { X = x } : s).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f with { MovementBudget = speed }).ToImmutableArray(),
                Places = basis.Military.Places.Select(p => p.Id == 2 ? p with { Position = new(5 * x + 2, 7) } : p).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var reference = new MilitaryRouteQueryContext(h.Engine.Snapshot, new(content.Military!));
        var days = reference.Estimate(new(901, 1, new(7, 7), 20000) { FormationId = 400, NavalFormationId = 800,
            Order = new(MilitaryOrderKind.AttackSettlement, null, 2) }, null).Days;
        Assert.True(days > (facility ? 24 : 60), days.ToString());
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Attack, 1).Submitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NearbyFacilitiesCanFightAcrossAnUnbuiltRegionWithoutMilitaryLinks(bool interveningRegion)
    {
        var basis = Fixture(4);
        var content = basis with
        {
            Settlements = [basis.Settlements[0] with { Soldiers = 0, Morale = 0 }, basis.Settlements[1],
                basis.Settlements[0] with { Id = 3, X = 4, Soldiers = 190854, Kind = SettlementKind.Facility },
                basis.Settlements[1] with { Id = 4, X = 10, Soldiers = 9000, Kind = SettlementKind.Facility }],
            Officers = basis.Officers.Select(o => o.State.OwnerId == 1 ? o with
                { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [3] = 1, [4] = 2, [5] = 2 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "harbor", [4] = "fort", [5] = "gap" },
            UnbuiltPlaces = [new(5, new(37, 7))],
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(3, new(22, 7), new(1, 1)) { Combat = basis.Military.Places[0].Combat })
                    .Add(new(4, new(52, 7), new(1, 1)) { Combat = basis.Military.Places[1].Combat }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 3 ? 1 : i % 20 < 7 ? 3 :
                    i % 20 == 7 && interveningRegion ? 5 : i % 20 < 12 ? 4 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var map = new StrategicGeography(content, new(content.Military!), h.Engine.Snapshot);
        Assert.Equal(!interveningRegion, map.Borders(3, 4));
        var report = h.Run(AiWork.Attack, 1);
        Assert.Equal(1, report.Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(3, command.SettlementId);
        Assert.Equal(4, command.Order.SettlementId);
    }

    [Theory]
    [InlineData("timely", 1)]
    [InlineData("waypoint", 1)]
    [InlineData("delayed", 0)]
    [InlineData("late", 0)]
    [InlineData("enough", 0)]
    public void OnlyTimelyTroopsCanCompleteAWaveAndAFullyCoveredTargetNeedsNoMore(string scenario, int expected)
    {
        // Our 20000 plus the timely 10000 clear 105% of 28000.
        var basis = WaveFixture(2, 28000);
        var content = basis with { Military = basis.Military! with
            { Formations = basis.Military.Formations.Add(basis.Military.Formations[0] with
                { Id = 600, MovementBudget = 1, SoldierCapacity = 100000 }) } };
        var h = new Harness(content, w => w with
        {
            Units = [new(901, 1, new(scenario == "late" ? 12 : 57, 7), scenario == "enough" ? 80000u : 10000u)
            {
                FormationId = scenario is "late" or "delayed" or "enough" ? 600 : 400, Morale = 100,
                ServicePlaceId = 1, Waypoint = scenario == "waypoint" ? new(42, 7) : null,
                DepartureDaysRemaining = scenario == "delayed" ? 9 : 0,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2)
            }],
            Simulation = w.Simulation with { NextUnitId = 902 }
        });
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
    }

    [Theory]
    [InlineData(20, 37, 1)]
    [InlineData(2, 37, 0)]
    [InlineData(2, 17, 0)]
    public void EnemyReinforcementsUseTheSameArrivalWindowAsTheOpening(int speed, int convoyX, int expected)
    {
        var basis = WaveFixture(2, 10000);
        var content = basis with { Military = basis.Military! with { Formations = basis.Military.Formations
            .Select(f => f with { MovementBudget = f.Id == 400 ? speed : 2 }).ToImmutableArray() } };
        var h = new Harness(content, w => w with
        {
            Units = [new(901, 2, new(convoyX, 2), 30000)
            {
                FormationId = 500, ServicePlaceId = 2, Morale = 90,
                Order = new(MilitaryOrderKind.Transport, null, 2)
            }],
            Simulation = w.Simulation with { NextUnitId = 902 }
        });
        var rescue = new MilitaryArrivalForecast(h.Engine.Snapshot, new(content.Military!)).Estimate(901);
        Assert.Equal(ArrivalEstimateStatus.Known, rescue.Status);
        Assert.Equal(convoyX == 17, rescue.Days > 20);
        Assert.Equal(expected, h.Run(AiWork.Attack, 1).Submitted);
        if (expected == 0) return;
        var attack = h.Engine.Snapshot.Units.Single(u => u.OwnerId == 1);
        var arrival = new MilitaryArrivalForecast(h.Engine.Snapshot, new(content.Military!)).Estimate(attack.Id);
        Assert.True(arrival.Days + 10 < rescue.Days);
    }

    [Theory]
    [InlineData(0, 3, 1)]
    [InlineData(3, 0, 0)]
    public void ADelegatedCorpsUsesItsGovernorForRiskAndCannotBorrowTheRulersArmy(
        int governor, int ruler, int expected)
    {
        var basis = SupportReliefFixture(4);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 40000, CorpsId = 3 }
                : s.Id == 2 ? s with { Soldiers = 15000 } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id switch
            {
                1 => o with { State = o.State with { Personality = ruler } },
                2 => o with { State = o.State with { Status = OfficerStatus.Governor, SettlementId = 3, Personality = governor } },
                3 or 4 => o with { State = o.State with { SettlementId = 3 } },
                _ => o
            }).ToArray(),
            Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 1, 2, new(3000, 3000))] }
        };
        var h = new Harness(content, automaticContext: true, corpsId: 3);
        Assert.Equal(expected, h.Run(AiWork.Attack, 1).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), command =>
        {
            Assert.Equal(3, command.SettlementId);
            Assert.Equal(10000u, command.Soldiers);
            Assert.DoesNotContain(1, command.OfficerIds);
        });
    }

    private static ScenarioInitialState TwoOrigins(int movement, uint defenders = 40000, bool nearLeader = false, int people = 4)
    {
        var basis = SupportReliefFixture(people);
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 30000 }
                : s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id == 4 || o.State.Id == (nearLeader ? 1 : 3)
                ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            Military = basis.Military! with { Formations = basis.Military.Formations.Select(f =>
                f with { MovementBudget = movement }).ToImmutableArray() }
        };
    }

    [Theory]
    // 39 steps to the wall at 3 per day, then ten days of provisions at 260 per day.
    [InlineData(5980, 23000, 0)] // Without the distant partner the attack loses its advantage.
    [InlineData(5980, 18000, 1)]
    [InlineData(5979, 18000, 0)]
    public void AColumnMustStillHaveAnAdvantageWithoutAnUnaffordablePartner(uint food, uint defenders, int expected)
    {
        var content = TwoOrigins(3, defenders, nearLeader: true);
        var both = new Harness(content);
        Assert.Equal(2, both.Run(AiWork.Attack).Submitted);
        Assert.True(both.Engine.Snapshot.Units.Single(u => u.ServicePlaceId == 3).DepartureDaysRemaining > 0);

        var h = new Harness(content, w => w with
        {
            Corps = w.Corps.Select(c => c with { Treasury = new(100000, food) }).ToArray()
        });
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
        if (expected == 0) return;
        var single = Assert.Single(h.Engine.Snapshot.Units);
        Assert.Equal(3, single.ServicePlaceId);
        Assert.Equal(0, single.DepartureDaysRemaining);
    }

    [Theory]
    [InlineData(7, 4)] // Equally distant support can meet the lead from the opposite side.
    [InlineData(22, 1)] // A much closer post on the same side can still win.
    public void ADelayedPincerCompetesOnArrivalAndTravelCost(int left, int supportingHome)
    {
        var basis = TwoOrigins(1, 23000, nearLeader: true, people: 6);
        var map = basis.Military!;
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s with
                { X = s.Id switch { 1 => left / 5, 2 => 10, _ => 8 } }), basis.Settlements[0] with { Id = 4, X = 19 }],
            Officers = basis.Officers.Select(o => o.State.Id is 5 or 6
                ? o with { State = o.State with { SettlementId = 4 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [4] = 4 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "east" },
            CityConnections = [.. basis.CityConnections, new(4, 2), new(2, 4)],
            Military = map with
            {
                Places = [.. map.Places.Select(p => p with { Position = new(p.Id switch { 1 => left, 2 => 52, _ => 42 }, 7) }),
                    map.Places[0] with { Id = 4, Position = new(97, 7) }],
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)((i % 20) switch
                    { < 5 => 1, < 9 => 3, < 15 => 2, _ => 4 })).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack, 2).Submitted);
        Assert.Equal(supportingHome, h.SingleDeployment().SettlementId);
        Assert.Equal(3, Assert.Single(Assert.Single(h.Military.Campaigns).Pending).HomeId);
    }

    [Theory]
    [InlineData(45, 28571, 9)]
    [InlineData(50, 28571, 10)]
    [InlineData(98, 28571, 19)]
    [InlineData(97, 28571, 20)]
    [InlineData(98, 28572, 19)]
    [InlineData(97, 28572, 20)]
    [InlineData(98, 50000, 0)]
    [InlineData(97, 50000, 0)]
    public void SynchronizingAcrossTurnsDoesNotChangeTheRequiredStrength(int cost, int defenders, int wait)
    {
        // At 105% plus one, 30,000 committed troops suffice through 28,571 defenders.
        var basis = TwoOrigins(100, (uint)defenders, nearLeader: true, people: 6);
        var map = basis.Military! with { Terrains = [new(0, cost, null)] };
        var h = new Harness(basis with { Military = map });
        var attack = h.Military.Run(AiWork.Attack, 2, h.State, new(1, TargetSettlementId: 2));
        if (wait == 0)
        {
            Assert.Equal(0, attack.Submitted);
            Assert.Empty(h.Engine.Snapshot.Units);
            return;
        }
        if (wait == 9)
        {
            Assert.Equal(2, attack.Submitted);
            Assert.Equal(wait, h.Engine.Snapshot.Units.Single(u => u.ServicePlaceId == 3).DepartureDaysRemaining);
            Assert.Empty(Assert.Single(h.Military.Campaigns).Pending);
            return;
        }
        var slow = h.SingleDeployment();
        var campaign = Assert.Single(h.Military.Campaigns);
        var fast = Assert.Single(campaign.Pending);
        Assert.Equal(defenders > 28571, !campaign.Reserves.IsEmpty);
        Assert.Equal(30000u, slow.Soldiers + fast.Soldiers);
        Assert.Equal(wait, fast.DepartureDay - h.Engine.Clock.DayNumber);
        var arrival = new MilitaryArrivalForecast(h.Engine.Snapshot, new(map));
        Assert.Equal(arrival.Estimate(Assert.Single(h.Engine.Snapshot.Units).Id).Days, wait + fast.MarchDays);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void AWeakWallJustifiesEarlyContactOnlyWhenTheLeadCanFightAlone(bool strongGarrison, int teams)
    {
        var basis = TwoOrigins(3, strongGarrison ? 22000u : 18000u, nearLeader: true, people: 6);
        var h = new Harness(basis, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = 50, MaxDurability = 500 } : s).ToArray()
        });
        Assert.Equal(teams, h.Military.Run(AiWork.Attack, 2, h.State, new(1, TargetSettlementId: 2)).Submitted);
        Assert.Equal(strongGarrison ? 7 : 0, h.Engine.Snapshot.Units.Single(u => u.ServicePlaceId == 3).DepartureDaysRemaining);
    }

    private static ScenarioInitialState ScheduledAttack(int period = 30)
    {
        var basis = TwoOrigins(1, 13000, nearLeader: true, people: 6);
        return basis with
        {
            // Both posts have a border with the objective even though one march takes two xun longer.
            Military = basis.Military! with { RegionIds = basis.Military.RegionIds.SetItem(2, 2) },
            AiPolicy = basis.AiPolicy with
            {
                WorkRules = basis.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Key == AiWork.Attack
                    ? new AiWorkRule(0, period, 3, true, true)
                    : p.Value with { Enabled = p.Key is AiWork.Retreat or AiWork.Deploy or AiWork.MoveOfficers or AiWork.Residual }),
            }
        };
    }

    [Fact]
    public void ComparisonDefersOneAttackAndPreservesTheNormalDailyReplay()
    {
        var content = ScheduledAttack(period: 10);
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic);
        var start = session.Capture();
        var comparison = AttackComparison.Run(content, start, 1, 2, 3);
        Assert.Equal(start.World.Clock, comparison.Baseline.FirstDeployment);
        Assert.Equal(start.World.Clock.DayNumber + 10, comparison.Deferred.FirstDeployment?.DayNumber);
        Assert.True(comparison.DeferredMinusBaseline.DeployedToTarget < 0);
        Assert.Equal(30, comparison.Deferred.Days);
        var initial = comparison.Initial.Forces.Single(f => f.ForceId == 1);
        Assert.Equal(0, initial.CombatDeployed);
        Assert.Single(comparison.Initial.HostileRelations);
        foreach (var branch in new[] { comparison.Baseline, comparison.Deferred })
        {
            var last = Assert.Single(branch.Checkpoints);
            Assert.Equal(branch.Days, last.Days);
            var force = last.Forces.Single(f => f.ForceId == 1);
            Assert.Equal(branch.Totals.DeployedToTarget, last.DeployedToTarget);
            Assert.True(force.CombatDeployed >= last.DeployedToTarget);
            Assert.Equal(branch.Totals.Food, force.Food.Stock);
            Assert.Equal(initial.Food.Stock + force.Food.Income - force.Food.Expense +
                force.Food.TransferIn - force.Food.TransferOut, force.Food.Stock);
        }
        for (int i = 0; i < 3; i++)
        {
            session.Apply(session.Request(new PrepareAdvanceOperation()));
            for (int day = 0; day < 10; day++) session.Apply(session.Request(new AdvanceDayOperation()));
        }
        Assert.Equal(Convert.ToHexString(SHA256.HashData(SaveService.Encode(session))), comparison.Baseline.FinalSaveSha256);
    }

    [Fact]
    public void ComparisonStopsSamplingAtConquestEvenWhenMoreXunsWereRequested()
    {
        var basis = ScheduledAttack(period: 10);
        var content = basis with
        {
            Terminal = new([1, 2], 350),
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 1, Durability = 1 } : s).ToArray()
        };
        var start = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic).Capture();
        var comparison = AttackComparison.Run(content, start, 1, 2, 36);
        foreach (var branch in new[] { comparison.Baseline, comparison.Deferred })
        {
            Assert.True(branch.Terminal);
            Assert.Equal(1, branch.TerminalResult?.WinningForceId);
            Assert.Equal("conquest", branch.TerminalResult?.Reason);
            var last = branch.Checkpoints[^1];
            Assert.Equal(branch.End, last.Clock);
            Assert.True(last.Days < 360);
            Assert.Single(branch.Checkpoints, c => c.Days == last.Days);
        }
    }

    [Fact]
    public void ComparisonSeparatesTransportAndReinforcementsFromCombatAndTreasuryIncome()
    {
        var session = GameSession.Start(Fixture(), 190, playerForceController: ControllerKind.Automatic);
        var world = session.Snapshot;
        var observations = new AttackObservations(1, 2, session.MilitaryRules, []);
        var convoy = MilitaryScenario.Column(901, 2, 22, 2000, new(MilitaryOrderKind.Return, null, 1)) with
            { FormationId = 500, Wounded = 50, CargoFood = 200 };
        var after = MilitaryScenario.WithUnits(world, convoy) with
        {
            Simulation = world.Simulation with
            {
                Tasks = [new(Guid.Empty, "reinforce", "ai:1", 1, 3, 1, world.Clock, world.Clock, 0, 0)
                    { Reinforcements = new(500, 80, 1) { Wounded = 20 } }]
            }
        };
        var account = new ResourceAccount(ResourceOwnerKind.Corps, 1);
        observations.Observe(new(SessionDisposition.Accepted, SessionRejection.None, [
            new UnitDeployedEvent(world.Clock, convoy.Id, 1, [2]),
            // The retired corps is absent from the end-of-operation snapshot.
            new ResourceChangedEvent(world.Clock, new(ResourceOwnerKind.Corps, 99), ResourceKind.Food,
                "force-eliminated", null, -70, -70, 0, 0, 2),
            new ResourceChangedEvent(world.Clock, account, ResourceKind.Food, "transport-load", convoy.Id, -200, -200, 0, 0, 1),
            new ResourceChangedEvent(world.Clock, account, ResourceKind.Food, "harvest", 1, 300, 200, 0, 100, 1)
        ], after));
        var forces = observations.Read(after, world.Clock).Forces;
        Assert.Equal(70, forces.Single(f => f.ForceId == 2).Food.Expense);
        var facts = forces.Single(f => f.ForceId == 1);
        Assert.Equal(0, facts.CombatDeployed);
        Assert.Equal(0, facts.Troops.Combat);
        Assert.Equal(2000, facts.Troops.Transport);
        Assert.Equal(500, facts.Troops.Reinforcements);
        Assert.Equal(70, facts.Troops.Wounded);
        Assert.Equal(new TreasuryFacts(100000, 200, 200, 0, 0, 200), facts.Food);
    }

    [Fact]
    public void ScheduledPartnerSurvivesSaveAndLeavesBetweenAttackWindows()
    {
        var content = ScheduledAttack();
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic);
        session.AdvanceXun();
        var partner = Assert.Single(session.Ai.Campaigns.Single(c => c.ForceId == 1).Pending);
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        var trace = new AttackDiagnostics(1);
        for (int i = 0; i < 2; i++)
        {
            var observed = restored.Apply(restored.Request(new AdvanceOperation()), trace);
            EventAssert.Equal(session.AdvanceXun().Events, observed.Events);
            StateAssert.Equal(session.Capture(), restored.Capture());
        }
        Assert.Contains(trace.Submissions, s => s.FromPending && s.Accepted && s.Command.SettlementId == partner.HomeId);
        Assert.Contains(session.Snapshot.Units, u => u.OwnerId == 1 && u.ServicePlaceId == partner.HomeId &&
            u.Order?.SettlementId == 2);
    }

    [Theory]
    [InlineData("onTime")]
    [InlineData("defenders")]
    [InlineData("withdrawn")]
    [InlineData("unrelated")]
    [InlineData("safeLead")]
    [InlineData("escortAhead")]
    [InlineData("reserveLost")]
    [InlineData("reserveKept")]
    [InlineData("smallerReserve")]
    [InlineData("replenished")]
    [InlineData("residentMoved")]
    [InlineData("reserveResidentMoved")]
    public void FastPartnerWaitsAtHomeAndRechecksTheCampaignAcrossOrderWindows(string change)
    {
        bool backed = change is "reserveLost" or "reserveKept" or "smallerReserve" or "reserveResidentMoved";
        var content = TwoOrigins(1, backed ? 40000u : 23000u, nearLeader: true, people: change == "escortAhead" ? 9 : 6);
        if (change == "replenished")
            content = content with { Settlements = content.Settlements.Select(s => s.Id == 3
                ? s with { Kind = SettlementKind.Facility, Soldiers = 20000 } : s).ToArray() };
        var h = new Harness(content);
        var strategy = new AiCorpsState(1, TargetSettlementId: 2);
        var state = h.State;
        var engine = h.Engine;
        Assert.Equal(1, h.Military.Run(AiWork.Attack, 2, state, strategy).Submitted);
        Assert.Equal(1, h.SingleDeployment().SettlementId);
        var campaign = Assert.Single(h.Military.Campaigns);
        var pending = Assert.Single(campaign.Pending);
        Assert.Equal(Assert.Single(engine.Snapshot.Units).Id, Assert.Single(campaign.RallyUnitIds));
        Assert.Equal(3, pending.HomeId);
        if (change == "replenished") Assert.Equal(2, pending.OfficerIds.Length);
        if (backed)
        {
            Assert.Equal(12001L, campaign.Reserves.Sum(r => (long)r.Soldiers));
            Assert.All(campaign.Reserves, r => Assert.DoesNotContain(r.CommanderId, h.SingleDeployment().OfficerIds));
        }
        Assert.Equal(20, pending.DepartureDay - engine.Clock.DayNumber);
        Assert.Equal(39, pending.MarchDays);
        for (int i = 1; i <= 2; i++)
        {
            state = state.WithCampaigns(1, h.Military.Campaigns);
            engine.EndControl(new("player"));
            engine.EndControl(new("ai:2"));
            engine.AdvanceXun();
            if (i == 1 && change is not ("onTime" or "reserveKept"))
            {
                var world = engine.Snapshot;
                if (change == "escortAhead")
                {
                    // Only the main column still needs the partner to wait a full xun.
                    var main = Assert.Single(world.Units);
                    var commander = world.Officers.First(o => o.SettlementId == 1 && !o.IsCommander);
                    var escort = MilitaryScenario.Column(900, commander.Id, main.Position.X + 5, 10000, main.Order!)
                        with { Policies = new(true, false, true, true) };
                    world = MilitaryScenario.WithUnits(world, main, escort);
                    state = state.WithCampaigns(1, [campaign with { RallyUnitIds = [main.Id, escort.Id] }]);
                }
                var altered = new Harness(content, _ => change switch
                {
                    "escortAhead" => world,
                    "replenished" => world with
                    {
                        Settlements = world.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 25000 } : s).ToArray()
                    },
                    "residentMoved" => world with
                    {
                        Officers = world.Officers.Select(o => o.SettlementId == 3 && !pending.OfficerIds.Contains(o.Id)
                            ? o with { SettlementId = 1 } : o).ToArray()
                    },
                    "reserveResidentMoved" => world with
                    {
                        Officers = world.Officers.Select(o => o.SettlementId == 1 && !campaign.Reserves.Any(r => r.CommanderId == o.Id)
                            ? o with { SettlementId = 3 } : o).ToArray()
                    },
                    "smallerReserve" => world with
                    {
                        Settlements = world.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 32000 } : s).ToArray()
                    },
                    "reserveLost" => world with
                    {
                        Settlements = world.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 10000 } : s).ToArray()
                    },
                    // The lead is now more than a xun ahead, but the target cannot reply.
                    "safeLead" => world with
                    {
                        Units = world.Units.Select(u => u with { Position = new(47, 7) }).ToArray()
                    },
                    "unrelated" => world with
                    {
                        Units = world.Units.Select(u => u with { Id = 900 }).ToArray(),
                        Officers = world.Officers.Select(o => o.UnitId is null ? o : o with { UnitId = 900 }).ToArray(),
                        Simulation = world.Simulation with { NextUnitId = 901 }
                    },
                    "withdrawn" => world with
                    {
                        Units = world.Units.Select(u => u with { Order = new(MilitaryOrderKind.Return, null, 1) }).ToArray()
                    },
                    "defenders" => world with
                    {
                        Settlements = world.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 90000 } : s).ToArray()
                    },
                    _ => throw new ArgumentOutOfRangeException(nameof(change))
                });
                state = state.Reconcile(altered.Engine.Snapshot, reviewCampaigns: true);
                var review = altered.Military.Run(AiWork.Attack, 2, state, strategy, continuationOnly: true);
                Assert.Equal(change == "safeLead" ? 1 : 0, review.Submitted);
                if (change is "smallerReserve" or "escortAhead")
                {
                    var updated = Assert.Single(altered.Military.Campaigns);
                    Assert.Equal(pending, Assert.Single(updated.Pending));
                    if (change == "smallerReserve") Assert.Equal(3601u, Assert.Single(updated.Reserves).Soldiers);
                    return;
                }
                Assert.All(altered.Military.Campaigns, c =>
                {
                    Assert.Empty(c.Pending);
                    Assert.Empty(c.Reserves);
                    Assert.Empty(c.RallyUnitIds);
                });
                return;
            }
            state = state.Reconcile(engine.Snapshot, reviewCampaigns: true);
            var report = h.Military.Run(AiWork.Attack, 2, state, strategy, continuationOnly: true);
            Assert.Equal(i == 1 ? 0 : 1, report.Submitted);
            Assert.Equal(i == 1 ? 1 : 0, Assert.Single(h.Military.Campaigns).Pending.Length);
        }
        var partner = Assert.IsType<DeployUnitCommand>(h.Commands[1]);
        Assert.Equal(pending.HomeId, partner.SettlementId);
        Assert.Equal(pending.Soldiers, partner.Soldiers);
        Assert.Equal(2, partner.Order.SettlementId);
        var forecast = new MilitaryArrivalForecast(engine.Snapshot, new(content.Military!));
        var arrivals = engine.Snapshot.Units.Select(u => forecast.Estimate(u.Id).Days!.Value).ToArray();
        Assert.Equal(2, arrivals.Length);
        Assert.InRange(arrivals.Max() - arrivals.Min(), 0, 10);
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(1, 0)]
    public void TwoOriginsWaitForOneAnotherOrDeclineAnUnsupportedWave(int movement, int expected)
    {
        var content = TwoOrigins(movement, people: 6);
        var h = new Harness(content);
        var rules = new MilitaryRulebook(content.Military!);
        var preview = new MilitaryArrivalForecast(h.Engine.Snapshot, rules);
        Assert.Equal(expected, h.Run(AiWork.Attack, 2).Submitted);
        if (expected == 0) return;
        var after = h.Engine.Snapshot;
        var near = after.Units.Single(u => u.ServicePlaceId == 3);
        var far = after.Units.Single(u => u.ServicePlaceId == 1);
        Assert.Equal(0, far.DepartureDaysRemaining);
        Assert.Equal(7, near.DepartureDaysRemaining); // 20 days from the far post, 13 from the near one.
        var arrival = new ArrivalEstimate(ArrivalEstimateStatus.Known, 20);
        foreach (var c in h.Commands.Cast<DeployUnitCommand>())
            Assert.Equal(arrival, preview.EstimateDeployment(new(c.SettlementId, c.FormationId, c.NavalFormationId,
                c.Order, c.Policies, c.DepartureDelayDays, c.Waypoint, c.Soldiers)));
        var forecast = new MilitaryArrivalForecast(after, rules);
        Assert.Equal(arrival, forecast.Estimate(near.Id));
        Assert.Equal(arrival, forecast.Estimate(far.Id));
    }
}
