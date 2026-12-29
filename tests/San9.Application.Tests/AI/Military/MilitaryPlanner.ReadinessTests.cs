using System.Collections.Immutable;
using San9.Application.AI.Personnel;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class CampaignMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(null, false, false, 1)]
    [InlineData(0, false, false, 0)]
    [InlineData(9, false, false, 1)]
    [InlineData(null, true, false, 0)]
    [InlineData(null, false, true, 0)]
    [InlineData(null, false, false, 0, 4487u)]
    [InlineData(null, false, false, 1, 4487u, 2)]
    public void APostReleasesItsLastResidentOnlyWhenUnneededAndSafe(int? delay, bool gathering, bool attackedCity,
        int moves, uint garrison = 0, int residents = 1)
    {
        var basis = PortApproach(1000);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id == 4 ? p with { Soldiers = garrison, Morale = garrison == 0 ? 0 : 100 } : p).ToArray(),
            Officers = basis.Officers.Select(p => p.State.OwnerId == 1 && (p.State.Id == 1 || p.State.Id > residents + 1)
                ? p with { State = p.State with { SettlementId = 1 } } : p).ToArray()
        };
        var h = new Harness(content, w => attackedCity ? EnemyArmy(w) : delay is int days ? MilitaryScenario.WithUnits(w,
            MilitaryScenario.Column(901, 3, 52, 5000, new(MilitaryOrderKind.Return, null, 4))
                with { DepartureDaysRemaining = days }) : w);
        var engine = h.Engine;
        var definition = new ScenarioSessionDefinition(content);
        var personnel = new PersonnelPlanner(engine, definition, 1, new(content, definition.MilitaryRules, engine.Snapshot),
            new("player"), new(_ => 0), c => engine.Execute(new("player"), c).Submission.Accepted);
        var state = gathering ? h.State.WithCampaigns(1, [new(1, 1, 2, 2, 2, 4, CampaignPhase.Preparing,
            null, engine.Clock.DayNumber)]) : h.State;
        var quotas = new Dictionary<int, long> { [1] = garrison == 0 ? 1 : 12, [4] = 0 };
        var report = personnel.Run(AiWork.MoveOfficers, 1, state, quotas, h.Military);
        Assert.Equal(moves, engine.Snapshot.Simulation.Tasks.Count(t => t.OriginSettlementId == 4 && t.Journey?.DestinationPlaceId == 1));
        Assert.Equal(0, report.Rejected);
    }

    [Fact]
    public void TrainingAndStaffingOnlyAdvanceAnUnmetRequirementOnce()
    {
        var h = new Harness(Fixture(3));
        var world = h.Engine.Snapshot;
        long day = world.Clock.DayNumber;
        var plan = new Campaign(1, 1, 2, 2, 2, 1, CampaignPhase.Preparing,
            new(30000, 3, 30000, 2, 62), day - 40);

        Campaign Review(Campaign old, int morale, int residents)
        {
            var next = world with
            {
                Settlements = world.Settlements.Select(p => p.Id == 1 ? p with { Morale = morale } : p).ToArray(),
                Officers = world.Officers.Where(p => p.OwnerId != 1 || p.Id <= residents).ToImmutableArray()
            };
            return Assert.Single(h.State.WithCampaigns(1, [old]).Reconcile(next, reviewCampaigns: true).Campaigns);
        }

        var training = Review(plan, 84, 2);
        Assert.Equal(day, training.ProgressDay);
        Assert.Equal(84, training.Preparation!.Morale);
        var trained = Review(training, 93, 2) with { ProgressDay = day - 20 };
        Assert.Equal(90, trained.Preparation!.Morale);
        Assert.Equal(trained, Review(trained, 100, 2));
        Assert.Equal(trained, Review(trained, 65, 2));
        var staffed = Review(trained, 90, 3);
        Assert.Equal(day, staffed.ProgressDay);
        Assert.Equal(3, staffed.Preparation!.Staffed);
    }

    [Theory]
    [InlineData(35000u)]
    [InlineData(45000u)]
    public void AStaffShortageDoesNotGenerateAnExtraConvoy(uint soldiers)
    {
        var basis = RearSupply();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = soldiers } :
                s.Id == 2 ? s with { Soldiers = 10000 } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.OwnerId == 1 && o.State.Id != 1
                ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with { FrontierCityReserve = 10000 } }
        };
        var h = new Harness(content);
        Assert.Equal(0, h.Run(AiWork.Attack).Submitted);
        var assembly = Assert.Single(h.Military.Campaigns);
        Assert.Equal(2, assembly.Preparation!.RequiredStaff);
        Assert.True(assembly.Preparation.RequiredGarrison <= soldiers);
        var noTransfer = new Harness(content with { AiPolicy = content.AiPolicy.Without(AiWork.MoveOfficers) });
        Assert.Equal(0, noTransfer.Run(AiWork.Attack).Submitted);
        Assert.Empty(noTransfer.Military.Campaigns);
        var state = h.State.WithCampaigns(1, [assembly]);
        Assert.Equal(0, h.Military.Run(AiWork.Transport, 1, state, state.Corps[0]).Submitted);
        var engine = h.Engine;
        var definition = new ScenarioSessionDefinition(content);
        var personnel = new PersonnelPlanner(engine, definition, 1, new(content, definition.MilitaryRules, engine.Snapshot),
            new("player"), new(_ => 0), c => engine.Execute(new("player"), c).Submission.Accepted);
        // The rear is exactly at its routine quota. One officer can still unlock the operation.
        var quotas = new Dictionary<int, long> { [1] = 1, [3] = 11 };
        Assert.Equal(1, personnel.Run(AiWork.MoveOfficers, 1, state, quotas).Submitted);
        var transfer = Assert.Single(engine.Snapshot.Simulation.Tasks);
        Assert.Equal(1, transfer.Journey?.DestinationPlaceId);
        Assert.Equal(0, personnel.Run(AiWork.MoveOfficers, 1, state, quotas).Submitted);
        Assert.Equal(0, h.Military.Run(AiWork.Attack, 1, state, state.Corps[0]).Submitted);
        Assert.Equal(1, Assert.Single(h.Military.Campaigns).Preparation!.Staffed);

        engine.EndControl(new("player"));
        engine.EndControl(new("ai:2"));
        engine.AdvanceXun();
        var arrived = state.Reconcile(engine.Snapshot, reviewCampaigns: true);
        Assert.Equal(2, Assert.Single(arrived.Campaigns).Preparation!.Staffed);
        Assert.Equal(1, h.Military.Run(AiWork.Attack, 1, arrived, arrived.Corps[0]).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(2, order.Order.SettlementId);
        Assert.Equal(1, order.SettlementId);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    public void AStaffQuotaCannotStripAnotherFrontOfItsOnlyCommander(int atFront, int expected)
    {
        var basis = SplitTransportFixture();
        var content = basis with
        {
            Officers = basis.Officers.Where(o => o.State.OwnerId != 1 || o.State.Id <= atFront + 1)
                .Select(o => o.State.OwnerId != 1 ? o : o with { State = o.State with
                    { SettlementId = o.State.Id <= atFront ? 1 : 3 } }).ToArray()
        };
        var h = new Harness(content);
        var engine = h.Engine;
        var definition = new ScenarioSessionDefinition(content);
        var geography = new StrategicGeography(content, definition.MilitaryRules, engine.Snapshot);
        Assert.True(geography.Frontier(1, 1));
        var personnel = new PersonnelPlanner(engine, definition, 1, geography, new("player"), new(_ => 0),
            c => engine.Execute(new("player"), c).Submission.Accepted);
        var campaign = new Campaign(1, 1, 2, 2, 2, 3, CampaignPhase.Preparing,
            new(30000, 2, 30000, 1, 90), engine.Snapshot.Clock.DayNumber);
        var quotas = new Dictionary<int, long> { [1] = 1, [3] = 2 };
        var state = h.State.WithCampaigns(1, [campaign]);
        Assert.Equal(expected, personnel.Run(AiWork.MoveOfficers, 1, state, quotas).Submitted);
        Assert.Equal(2, Staffing.ResidentCounts(engine.Snapshot)[1]);
    }

    [Theory]
    [InlineData(63000, 0, 5, true)]
    [InlineData(63000, 30, 5, false)]
    [InlineData(63000, 30, 6, true)]
    [InlineData(65000, 0, 5, false)]
    [InlineData(65000, 0, 6, true)]
    public void FutureCommandersCannotBeCountedAsPartOfTodaysOpening(int defenders, int period, int orders, bool prepare)
    {
        // With five orders, a sixth commander can only contribute in the next window.
        var basis = SplitTransportFixture();
        var jobs = basis.AiPolicy.WorkRules;
        var content = basis with
        {
            // The rear can send its carrier on a round trip, but cannot transfer its only officer.
            Officers = basis.Officers.Where(p => p.State.Id is not (>= 3 and <= 6)).ToArray(),
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 70000 } :
                s.Id == 2 ? s with { Soldiers = (uint)defenders } : s).ToArray(),
            AiPolicy = basis.AiPolicy with
            {
                WorkRules = jobs.SetItem(AiWork.Attack, jobs[AiWork.Attack] with { PeriodDays = period }),
                Military = basis.AiPolicy.Military with { FrontierCityReserve = 10000 }
            }
        };
        var h = new Harness(content);
        Assert.Equal(0, h.Run(AiWork.Attack, orders).Submitted);
        Assert.Equal(prepare, !h.Military.Campaigns.IsEmpty);
        var state = h.State.WithCampaigns(1, h.Military.Campaigns);
        Assert.Equal(prepare ? 1 : 0, h.Military.Run(AiWork.Transport, 1, state, state.Corps[0]).Submitted);
        if (prepare) Assert.Equal((uint)(defenders * 105 / 100 + 1 - 60000),
            Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands)).Soldiers);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(20, 10)]
    public void TwoBasesOnlyMobilizeWhenTheirCombinedOpeningCanFight(int orders, int teams)
    {
        var basis = SplitTransportFixture();
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 197432 } :
                s.Id == 2 ? s with { Soldiers = 104000 } : s).ToArray()
        });
        var attack = h.Run(AiWork.Attack, orders);
        Assert.Equal(teams, attack.Submitted);
        if (teams > 0)
        {
            var columns = h.Commands.Cast<DeployUnitCommand>().ToArray();
            Assert.Equal(new[] { 1, 3 }, columns.Select(c => c.SettlementId).Distinct().Order());
            Assert.All(columns, c => Assert.Equal(2, c.Order.SettlementId));
            return;
        }
        // No race to stockpile soldiers the commanders cannot deploy in time.
        Assert.Empty(h.Military.Campaigns);
        Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public void IndependentBasesShareTheNextAttackWindow(int slots, int expected)
    {
        var basis = SeparateFronts();
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(p => p.OwnerId == 1 ? p with { Morale = 82 } : p).ToArray()
        });
        Assert.Equal(0, h.Run(AiWork.Attack, slots).Submitted);
        var plans = h.Military.Campaigns;
        Assert.Equal(expected, plans.Length);
        Assert.Equal(new[] { 3, 1 }.Take(expected), plans.Select(p => p.BaseId));
        Assert.Equal(new[] { 4, 2 }.Take(expected), plans.Select(p => p.ObjectiveId));
        Assert.All(plans, p => Assert.Equal(82, p.Preparation!.Morale));
    }

    // Base 5 is close to both gates. Base 6 is the only alternative for gate 1.
    private static ScenarioInitialState TwoGates(bool alternative = true)
    {
        var basis = ExposedFront();
        var map = basis.Military!;
        return basis with
        {
            Settlements = [.. basis.Settlements.Select(p => p.Id == 4 ? p with { Soldiers = 85000 } : p),
                basis.Settlements[0] with { Id = 5, X = 2, Y = 5, Soldiers = 20000 },
                basis.Settlements[0] with { Id = 6, X = 8, Y = 3, Soldiers = alternative ? 20000u : 10000u }],
            Officers = [.. basis.Officers.Select(o => o.State.Id is >= 3 and <= 6 ?
                    o with { State = o.State with { SettlementId = o.State.Id <= 4 ? 5 : 6 } } : o),
                .. Enumerable.Range(110, 5).Select(id => new OfficerInitialState($"enemy.{id}",
                    basis.Officers[^1].State with { Id = id, SettlementId = 4 }))],
            CityConnections = [.. basis.CityConnections, new(5, 1), new(5, 3), new(6, 1)],
            RegionCityIds = new(basis.RegionCityIds) { [5] = 5, [6] = 6 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "between", [6] = "west" },
            Military = map with
            {
                Places = [.. map.Places, map.Places[0] with { Id = 5, Position = new(12, 27) },
                    map.Places[0] with { Id = 6, Position = new(42, 17) }],
                TerrainIds = map.TerrainIds.Select((id, i) => i / 20 == 8 ? 0 : id).ToImmutableArray(),
                RegionIds = map.RegionIds.SetItem(102, 5).SetItem(68, 6)
            }
        };
    }

    [Theory]
    [InlineData(65000u, 8000)]
    [InlineData(85000u, 20000)]
    public void OneRearColumnCanCoverTwoAlternativesButNotTwoPartialDefenses(uint enemy, long reserved)
    {
        var basis = TwoGates();
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id switch
            {
                1 => p with { Soldiers = 27000 },
                2 => p with { Soldiers = enemy },
                4 => p with { Soldiers = 1000 },
                _ => p
            }).ToArray(),
            CityConnections = [.. basis.CityConnections, new(3, 2), new(2, 3)],
            Military = basis.Military! with { RegionIds = basis.Military.RegionIds.SetItem(210, 2) }
        });
        h.Run(AiWork.Deploy);
        var assignments = h.Military.Defenses;
        Assert.Equal(2, assignments.Count);
        Assert.All(assignments, a => Assert.Equal(2, a.ThreatId));
        Assert.Equal(reserved, assignments.Sum(a => a.Reserve));
        if (reserved == 8000)
        {
            Assert.All(assignments, a => Assert.Equal(5, a.ReserveId));
            Assert.Single(assignments, a => a.CommanderId.HasValue);
            var home = h.Military.StaffingIntel().Holdings.Homes[5];
            Assert.Equal(18000, home.Hold());
            Assert.All(assignments, a => Assert.False(home.Covers(a.PlaceId, false)));
            h.Run(AiWork.Transport);
            Assert.Equal(6, Assert.Single(h.Commands.OfType<TransportUnitCommand>()).SettlementId);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASharedReserveIsOnlyCountedOnceAndKeepsTheSecondGateReachable(bool alternative)
    {
        var h = new Harness(TwoGates(alternative));
        h.Run(AiWork.Attack);
        var assignments = h.Military.Defenses.OrderBy(p => p.PlaceId).ToArray();
        Assert.Equal([1, 3], assignments.Select(p => p.PlaceId));
        if (alternative)
        {
            Assert.Equal(6, assignments[0].ReserveId);
            Assert.Equal(5, assignments[1].ReserveId);
            Assert.NotEqual(assignments[0].CommanderId, assignments[1].CommanderId);
        }
        else Assert.Equal(5, Assert.Single(assignments, p => p.ReserveId.HasValue).ReserveId);
        Assert.Equal(alternative ? 20000 : 10000, assignments.Sum(p => p.Reserve));
    }

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 1)]
    [InlineData(true, false, 1)]
    public void BothGatesReceiveTimelyReliefUnlessTheSecondIsAlreadySafe(bool withdrew, bool covered, int orders)
    {
        var basis = TwoGates();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id is 1 or 3 ?
                p with { Soldiers = 12000, Durability = 600, MaxDurability = 600 } : p).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f.Id == 400
                    ? f with { Combat = new(10, 10, 10, 10, 50) } : f).ToImmutableArray(),
                Places = basis.Military.Places.Select(p => p with { Combat = new(10, 10, 10, 10, 50) }).ToImmutableArray()
            }
        };
        var h = new Harness(content, w =>
        {
            var attack = EnemyArmy(w);
            var units = attack.Units.ToList();
            var people = attack.Officers.ToArray();
            if (!withdrew)
            {
                int i = Array.FindIndex(people, p => p.Id == 110);
                people[i] = people[i] with { SettlementId = null, UnitId = 901 };
                units.Add(units[0] with
                {
                    Id = 901, Position = new(57, 67), ServicePlaceId = 4, CommanderId = 110,
                    Order = new(MilitaryOrderKind.AttackSettlement, null, 3),
                    MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(110, BattleRank.Middle))
                });
            }
            if (covered)
            {
                int i = Array.FindIndex(people, p => p.Id == 8);
                people[i] = people[i] with { SettlementId = null, UnitId = 902 };
                units.Add(new(902, 1, new(12, 62), 10000)
                {
                    FormationId = 400, Morale = 100, CorpsId = 1, ServicePlaceId = 1, CommanderId = 8,
                    Order = new(MilitaryOrderKind.Return, null, 3),
                    MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(8, BattleRank.Middle))
                });
            }
            return attack with
            {
                Units = [.. units], Officers = [.. people], Simulation = attack.Simulation with { NextUnitId = 903 }
            };
        });
        var report = h.Run(AiWork.Deploy);
        var aid = h.Commands.OfType<DeployUnitCommand>().Where(c => c.Order.Kind == MilitaryOrderKind.Return).ToArray();
        Assert.Equal(0, report.Rejected);
        Assert.Equal(orders, aid.Length);
        Assert.Contains(aid, a => a.Order.SettlementId == 1);
        if (orders == 2)
        {
            Assert.Contains(aid, a => a.SettlementId == 6 && a.Order.SettlementId == 1);
            Assert.Contains(aid, a => a.SettlementId == 5 && a.Order.SettlementId == 3);
        }
        Assert.Equal(orders, aid.SelectMany(c => c.OfficerIds).Distinct().Count());
    }
}
