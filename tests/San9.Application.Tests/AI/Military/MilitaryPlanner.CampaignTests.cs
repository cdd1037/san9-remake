using System.Collections.Immutable;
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

public sealed partial class CampaignMilitaryPlannerTests : MilitaryPlannerFixture
{
    // The senior commander's large city faces the tougher opponent. Neither front
    // can use the other's troops, but they compete for the same work budget.
    private static ScenarioInitialState SeparateFronts()
    {
        var basis = Fixture(10);
        var map = basis.Military!;
        return basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { Soldiers = 20000 },
                basis.Settlements[0] with { Id = 3, Y = 13, Soldiers = 25000 },
                basis.Settlements[1] with { Id = 4, Y = 13, Soldiers = 1000 }],
            Officers = basis.Officers.Select(o => o.State.Id is 9 or 10
                ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            CityConnections = [new(1, 2), new(2, 1), new(3, 4), new(4, 3)],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 3, [4] = 4 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "south", [4] = "east" },
            Military = map with
            {
                Height = 16,
                // The two fronts are separated by a costly crossing. Friendly relief
                // can still cross in time, but diagonal attacks take over two xun.
                Terrains = [.. map.Terrains, new(1, 20, null)],
                TerrainIds = Enumerable.Range(0, 320).Select(i => i / 20 == 8 ? 1 : 0).ToImmutableArray(),
                Places = [.. map.Places, map.Places[0] with { Id = 3, Position = new(7, 67) },
                    map.Places[1] with { Id = 4, Position = new(67, 67) }],
                RegionIds = Enumerable.Range(0, 320).Select(i => (int?)(1 + (i / 20 >= 8 ? 2 : 0) +
                    (i % 20 >= 10 ? 1 : 0))).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 2)]
    public void CampaignsCompareFrontsBeforeAllocatingTheLargestArmy(int limit, int fronts)
    {
        var h = new Harness(SeparateFronts());
        var report = h.Run(AiWork.Attack, limit);
        Assert.Equal(0, report.Rejected);
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(3, orders[0].SettlementId);
        Assert.Equal(4, orders[0].Order.SettlementId);
        Assert.Equal(fronts, orders.Select(c => c.Order.SettlementId).Distinct().Count());
        Assert.Equal(fronts, h.Military.Campaigns.Count(c => c.Phase == CampaignPhase.Advancing));
        Assert.Equal(orders.Sum(o => o.OfficerIds.Length), orders.SelectMany(o => o.OfficerIds).Distinct().Count());
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(500, 4)]
    public void FinalFormationPaysForFireTheFastSurveyCouldCrossBeforeCombat(int power, int target)
    {
        var basis = SeparateFronts();
        var map = basis.Military!;
        // The fast survey crosses the northern battery in less than a day.
        // Both fronts use the same slower formation once the army is assembled.
        var siege = map.Formations[0] with { Id = 600, Combat = new(30, 400, 300, 30, 10) };
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id switch
            {
                2 => s with { Soldiers = 1000 },
                4 => s with { Soldiers = 4000 },
                _ => s
            }), basis.Settlements[1] with { Id = 5, Kind = SettlementKind.Facility, X = 7, Y = 2, Soldiers = 4000 }],
            RegionCityIds = new(basis.RegionCityIds) { [5] = 2 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "battery" },
            Military = map with
            {
                BlockedCells = [.. Enumerable.Range(0, map.Width).Select(x => new MapCell(x, 8))],
                Formations = map.Formations.SetItem(0, map.Formations[0] with { MovementBudget = 100 }).Add(siege),
                Places = [.. map.Places, map.Places[1] with { Id = 5, Position = new(37, 12),
                    Attack = new(12, false), Combat = new(power, 1, 1, 1, 10) }],
                RegionIds = map.RegionIds.SetItem(47, 5)
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var order = h.SingleDeployment();
        Assert.Equal(600, order.FormationId);
        Assert.Equal(target, order.Order.SettlementId);
    }

    [Fact]
    public void CancellingALatePartnerFreesItsBaseForTheOtherFront()
    {
        var h = new Harness(SeparateFronts(), w => MilitaryScenario.WithUnits(w with
        {
            Settlements = w.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = 10000 },
                2 => s with { Soldiers = 90000 },
                _ => s
            }).ToArray()
        }, MilitaryScenario.Column(900, 2, 37, 10000, new(MilitaryOrderKind.AttackSettlement, null, 2))));
        long today = h.Engine.Clock.DayNumber;
        var prior = new Campaign(1, 1, 2, 2, 2, 1, CampaignPhase.Advancing, null, today)
        {
            RallyUnitIds = [900], Pending = [new(3, 10000, [9], today + 10, 3, null)]
        };
        var state = h.State.WithCampaigns(1, [prior]);
        h.Military.Run(AiWork.Attack, 2, state, state.Corps[0]);
        Assert.Empty(h.Military.Campaigns.Single(c => c.ObjectiveId == 2).Pending);
        var attack = h.SingleDeployment();
        Assert.Equal(3, attack.SettlementId);
        Assert.Equal(4, attack.Order.SettlementId);
        Assert.Contains(9, attack.OfficerIds);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 4)]
    public void AReadyCounterattackOutweighsASlightlyCheaperCapture(bool ready, int expected)
    {
        var basis = SeparateFronts();
        var map = basis.Military!;
        var enemy = basis.Officers.Single(p => p.State.Id == 100);
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = 25000 },
                2 => s with { Soldiers = 1000 },
                4 => s with { Soldiers = 2000 },
                _ => s
            }), basis.Settlements[1] with { Id = 5, X = 18, Soldiers = 120000, Morale = ready ? 100 : 50 }],
            Officers = [.. basis.Officers, .. Enumerable.Range(101, 5).Select(id => enemy with
                { State = enemy.State with { Id = id, SettlementId = 5, Status = OfficerStatus.Serving } })],
            CityConnections = [.. basis.CityConnections, new(2, 5), new(5, 2)],
            RegionCityIds = new(basis.RegionCityIds) { [5] = 5 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "reserve" },
            Military = map with
            {
                // The defending reserve can counter at 2 but has no open road to 4.
                BlockedCells = [.. Enumerable.Range(0, map.Width).Select(x => new MapCell(x, 8))],
                Places = [.. map.Places, map.Places[1] with { Id = 5, Position = new(92, 7) }],
                RegionIds = map.RegionIds.Select((id, i) => i / 20 < 6 && i % 20 >= 17 ? 5 : id).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(expected, h.SingleDeployment().Order.SettlementId);
    }

    [Theory]
    [InlineData(2, 0, 5000, 0)]
    [InlineData(3, 0, 5000, 1)]
    [InlineData(3, 60, 5000, 0)]
    [InlineData(4, 0, 10000, 1)] // Fill the vacancy from the staff left after the attack.
    public void EmptyingAForwardPostTakesTheLastDeputyOrMovesTheRemainingOfficers(int staff, int wait, uint draft, int moves)
    {
        var basis = PortApproach(1, range: 1);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id switch
            {
                1 => p with { DraftPopulation = draft },
                4 => p with { Soldiers = 5000, DraftPopulation = 0 },
                _ => p
            }).ToArray(),
            Forces = basis.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 3 } : f).ToArray(),
            Officers = basis.Officers.Where(p => p.State.OwnerId != 1 || p.State.Id <= staff + 1)
                .Select(p => p.State.Id switch
                {
                    1 => p with { State = p.State with { SettlementId = 1 } },
                    3 => p with { State = p.State with { Status = OfficerStatus.Strategist } },
                    _ => p
                }).ToArray(),
            AiPolicy = basis.AiPolicy with
            {
                WorkRules = basis.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Key switch
                {
                    AiWork.MoveOfficers => p.Value with { OpeningWaitDays = wait, MaximumAttempts = 1 },
                    AiWork.Attack => p.Value,
                    _ => p.Value with { OpeningWaitDays = 10000 }
                }),
            }
        };
        var h = new Harness(content, automaticContext: true);
        var definition = new ScenarioSessionDefinition(content);
        List<AiWorkReport> reports = [];
        AiTurnRunner.Run(h.Engine, definition, h.Engine.Snapshot.Simulation.Controls[0], h.State, [], reports,
            new(content, definition.MilitaryRules));
        var world = h.Engine.Snapshot;
        Assert.Equal(0u, h.Engine.GetSettlement(4)!.Soldiers);
        int deployed = Assert.Single(world.Units).MemberPositions.Count;
        Assert.Equal(staff == 2 ? 2 : staff - 1, deployed);
        Assert.Equal(moves, reports.Where(r => r.Work == AiWork.MoveOfficers).Sum(r => r.Submitted));
        Assert.Equal(moves, world.Simulation.Tasks.Count(t => t.Journey?.DestinationPlaceId == 1));
        Assert.Equal(staff - deployed - moves, world.Officers.Count(p => p.SettlementId == 4 && p.UnitId is null));
    }

    [Theory]
    [InlineData(100, 25000)]
    [InlineData(60, 30000)]
    public void AForwardPostCanLaunchButDoesNotEmptyItselfIntoAMobileEnemy(int morale, uint soldiers)
    {
        var basis = PortApproach(20000);
        var enemy = basis.Officers[^1];
        var content = basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id switch
            {
                2 => p with { Morale = morale },
                4 => p with { Soldiers = 30000 },
                _ => p
            }).ToArray(),
            Officers = [.. basis.Officers, enemy with { State = enemy.State with { Id = 101, Status = OfficerStatus.Serving } }]
        };
        var h = new Harness(content);
        h.Military.Run(AiWork.Attack, 2, h.State, new(1, TargetSettlementId: 2));
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(orders, order => Assert.Equal(2, order.Order.SettlementId));
        Assert.Equal(soldiers, orders.Sum(o => (long)o.Soldiers));
    }

    [Theory]
    [InlineData(100, 20000, 4000, 5000)] // Leave 15,000 at home against the neighboring city.
    [InlineData(60, 20000, 4000, 10000)]
    [InlineData(100, 40000, 0, 15000)]
    [InlineData(100, 40000, 1, 15000)]
    [InlineData(60, 40000, 1, 5000)]
    public void AReadyNeighborAffectsBothTheHomeGuardAndTheOutpostAssault(
        int morale, uint home, uint defenders, uint expected)
    {
        var basis = PortApproach(25000, range: 1);
        var enemy = basis.Officers[^1];
        var content = basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id switch
            {
                2 => p with { Morale = morale },
                3 => p with { Soldiers = defenders, Morale = defenders == 0 ? 0 : p.Morale },
                4 => p with { Soldiers = home },
                _ => p
            }).ToArray(),
            Officers = [.. basis.Officers, enemy with { State = enemy.State with { Id = 101, Status = OfficerStatus.Serving } }]
        };
        // With the ruler staying behind, each commander can take at most 10,000.
        var h = new Harness(content, w => w with
        {
            Officers = w.Officers.Select(o => o.Id == 1 ? o with { SettlementId = 1 } : o).ToArray()
        });
        h.Military.Run(AiWork.Attack, 2, h.State, new(1, TargetSettlementId: 3));
        var orders = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(orders, order => Assert.Equal(3, order.Order.SettlementId));
        Assert.Equal(expected, orders.Sum(o => (long)o.Soldiers));
    }

    [Theory]
    [InlineData(374u, 5000u)]
    [InlineData(9000u, 15000u)]
    public void TheSizeAndCommandOfAnUnstaffedRaidMatchItsGarrison(uint defenders, uint soldiers)
    {
        var basis = PortApproach(1000, range: 1);
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id == 3 ? p with { Soldiers = defenders } : p).ToArray()
        });
        h.Military.Run(AiWork.Attack, 1, h.State, new(1, TargetSettlementId: 3));
        var order = h.SingleDeployment();
        Assert.Equal(3, order.Order.SettlementId);
        Assert.Equal(soldiers, order.Soldiers);
        if (soldiers == 5000)
        {
            Assert.Single(order.OfficerIds);
            Assert.DoesNotContain(1, order.OfficerIds);
        }
        else Assert.Contains(1, order.OfficerIds);
    }

    [Theory]
    [InlineData(0u, 7000)]
    [InlineData(374u, 7001)]
    public void ADetachmentPrioritizesFacilityAttacksOnlyAgainstAGarrison(uint defenders, int expected)
    {
        var basis = PortApproach(1000, range: 1);
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id == 3
                ? p with { Soldiers = defenders, Morale = defenders == 0 ? 0 : p.Morale } : p).ToArray(),
            Officers = basis.Officers.Select(p => p with { State = p.State with { LearnedTactics = [7000, 7001] } }).ToArray(),
            Military = basis.Military! with
            {
                // Enemy posts require a formation other than the march formation.
                Formations = basis.Military.Formations.Add(basis.Military.Formations[0] with { Id = 401, MovementBudget = 15 }),
                Tactics = [new(7000, 0, TacticEffect.Martial, 30, 1, 0, true, false, [400, 401]),
                    new(7001, 3, TacticEffect.Martial, 10, 1, 0, true, true, [400, 401])]
            }
        });
        h.Military.Run(AiWork.Attack, 1, h.State, new(1, TargetSettlementId: 3));
        var order = h.SingleDeployment();
        Assert.Equal(3, order.Order.SettlementId);
        Assert.Equal(401, order.FormationId);
        Assert.Equal(expected, order.Tactics[order.OfficerIds[0]]);
    }

    [Fact]
    public void AnExistingCampaignCanOutweighASmallOpportunityAndADirectOrderOverridesIt()
    {
        var content = SeparateFronts();
        var a = new Harness(content);
        var state = a.State with { Campaigns = [new(1, 1, 2, 2, 2, 1, CampaignPhase.Preparing,
            new(35000, 3, 34000, 3, 90), a.Engine.Snapshot.Clock.DayNumber)] };
        a.Military.Run(AiWork.Attack, 1, state, state.Corps[0]);
        Assert.Equal(2, a.SingleDeployment().Order.SettlementId);
        var b = new Harness(content);
        b.Military.Run(AiWork.Attack, 1, state, new(1, TargetSettlementId: 4));
        Assert.Equal(4, b.SingleDeployment().Order.SettlementId);
    }

    [Fact]
    public void AFailedSubmissionDoesNotCreateAnAdvancingCampaign()
    {
        var trace = new AttackDiagnostics(1);
        var h = new Harness(SeparateFronts(), reject: true, diagnostics: trace);
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Rejected);
        var failed = Assert.Single(trace.Submissions);
        Assert.Equal(AiWork.Attack, failed.Work);
        Assert.False(failed.Accepted);
        Assert.False(failed.FromPending);
        Assert.Contains(trace.Candidates, c => c.TargetId == failed.Command.Order.SettlementId &&
            c is { Request: null, Forecast: not null, Assessment: AttackAssessment.Proposed });
        Assert.DoesNotContain(h.Military.Campaigns, c => c.Phase == CampaignPhase.Advancing);
    }

    private static ScenarioInitialState RearSupply()
    {
        var basis = SplitTransportFixture();
        // The rear donor can supply the base, but cannot join the first wave across the ridge.
        var map = basis.Military!;
        return basis with { Military = map with
        {
            Terrains = [.. map.Terrains, new(1, 39, null)],
            TerrainIds = map.TerrainIds.Select((id, i) => i % 20 == 4 ? 1 : id).ToImmutableArray()
        } };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWeakBaseRequestsOnlyItsShortfallAndDoesNotSpendAnIncomingConvoy(bool moveAssembly)
    {
        var basis = RearSupply();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 15000 } :
                s.Id == 2 ? s with { Soldiers = 10000 } : s).ToArray(),
            AiPolicy = (moveAssembly ? basis.AiPolicy.Without(AiWork.Recruit) : basis.AiPolicy) with
            {
                Military = basis.AiPolicy.Military with { FrontierCityReserve = 10000 }
            }
        };
        var h = new Harness(content);
        var prior = h.State;
        if (moveAssembly)
        {
            // The old base cannot join the opening across the ridge. Its garrison
            // is available for a convoy only once the assembly moves to city 1.
            prior = prior.WithCampaigns(1, [new(1, 1, 2, 2, 2, 3, CampaignPhase.Preparing,
                new(100000, 5, 100000, 5, 90), h.Engine.Clock.DayNumber)]);
            Assert.Equal(0, h.Military.Run(AiWork.Transport, 1, prior, prior.Corps[0]).Submitted);
            var stranded = new Harness(content with { AiPolicy = content.AiPolicy.Without(AiWork.Transport) });
            Assert.Equal(0, stranded.Run(AiWork.Attack).Submitted);
            Assert.Empty(stranded.Military.Campaigns);
        }
        Assert.Equal(0, h.Military.Run(AiWork.Attack, 20, prior, prior.Corps[0]).Submitted);
        var request = Assert.Single(h.Military.Campaigns);
        Assert.Equal(CampaignPhase.Preparing, request.Phase);
        Assert.Equal(1, request.BaseId);
        Assert.Equal(2, request.ObjectiveId);
        var state = h.State.WithCampaigns(1, [request]);
        Assert.Equal(1, h.Military.Run(AiWork.Transport, 1, state, state.Corps[0]).Submitted);
        var convoy = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, convoy.SettlementId);
        Assert.Equal(1, convoy.DestinationId);
        Assert.Equal(request.Preparation!.RequiredGarrison - 15000, convoy.Soldiers);
        Assert.Equal(0, h.Military.Run(AiWork.Attack, 1, state, state.Corps[0]).Submitted);
        Assert.Equal(CampaignPhase.Gathering, Assert.Single(h.Military.Campaigns).Phase);
        Assert.Equal(0, h.Military.Run(AiWork.Transport, 1, state, state.Corps[0]).Submitted);
    }

    [Fact]
    public void TakingTheCoveringCityOpensTheNextLegAndLosingTheBaseCancelsIt()
    {
        var h = new Harness(PortApproach(6948));
        h.Military.Run(AiWork.Attack, 1, h.State, new(1, TargetSettlementId: 3));
        var operations = h.State.WithCampaigns(1, h.Military.Campaigns);
        var plan = Assert.Single(operations.Campaigns);
        Assert.Equal(3, plan.ObjectiveId);
        Assert.Equal(2, plan.TargetId);
        var w = h.Engine.Snapshot;
        var taken = w with { Settlements = w.Settlements.Select(s => s.Id == 2
            ? s with { OwnerId = 1, CorpsId = 1 } : s).ToArray() };
        var linked = operations.Reconcile(taken);
        var follow = Assert.Single(linked.Campaigns);
        Assert.Equal(3, follow.TargetId);
        Assert.Equal(2, follow.BaseId);
        Assert.Equal(CampaignPhase.Regrouping, follow.Phase);
        Assert.Empty(linked.Reconcile(w).Campaigns);
        var unclaimed = taken with
        {
            Settlements = taken.Settlements.Select(s => s.Id == 3
                ? s with { OwnerId = null, CorpsId = null, Soldiers = 0 } : s).ToArray()
        };
        Assert.Empty(operations.Reconcile(unclaimed).Campaigns);
        var defeated = unclaimed with { Forces = unclaimed.Forces.Select(f => f.Id == 2
            ? f with { IsEliminated = true, LeaderId = null } : f).ToArray() };
        var remaining = Assert.Single(operations.Reconcile(defeated).Campaigns);
        Assert.Null(remaining.OpponentId);
        Assert.Equal(3, remaining.ObjectiveId);
        Assert.Equal(2, remaining.BaseId);
        Assert.Empty(operations.Reconcile(defeated with { Settlements = defeated.Settlements.Select(s =>
            s.Id == 3 ? s with { OwnerId = 4, CorpsId = 4 } : s).ToArray() }).Campaigns);
        var captured = taken with { Settlements = taken.Settlements.Select(s => s.Id == 3
            ? s with { OwnerId = 1, CorpsId = 1 } : s).ToArray() };
        Assert.Equal(CampaignPhase.Securing, Assert.Single(linked.Reconcile(captured).Campaigns).Phase);
        Assert.Empty(operations.Reconcile(w with { Relations = [new(1, 2, 90)] }).Campaigns);
    }

    [Fact]
    public void SavePreservesCampaignIdentityAndRejectsDuplicateOrFuturePlans()
    {
        var content = Fixture();
        var envelope = SaveService.Capture(GameSession.Start(content, 190));
        var session = envelope.Session;
        var campaign = new Campaign(1, 1, 2, 2, 2, 1, CampaignPhase.Preparing,
            new(30000, 3, 20000, 2, 82), session.World.Clock.DayNumber);
        GameSession Read(params Campaign[] entries) => SaveService.Decode(CanonicalJson.Encode(envelope with
        {
            Session = session with { Ai = session.Ai with { Campaigns = [.. entries] } }
        }), content);
        var missing = System.Text.Json.Nodes.JsonNode.Parse(CanonicalJson.Encode(envelope))!;
        Assert.True(missing["session"]!["ai"]!.AsObject().Remove("campaigns"));
        Assert.Equal(SaveFailure.InvalidFormat, Assert.Throws<SaveException>(() =>
            SaveService.Decode(System.Text.Encoding.UTF8.GetBytes(missing.ToJsonString()), content)).Failure);
        var loaded = Read(campaign);
        Assert.Equal(campaign, Assert.Single(loaded.Ai.Campaigns));
        Assert.Equal(SaveService.Encode(loaded), SaveService.Encode(SaveService.Decode(SaveService.Encode(loaded), content)));
        var departure = new CampaignDeparture(1, 10000, [2, 3], campaign.ProgressDay + 21, 36, null);
        var scheduled = campaign with { Phase = CampaignPhase.Advancing, Preparation = null, Pending = [departure], RallyUnitIds = [0] };
        // An assigned unit ID can outlive its column until the next campaign review.
        session = session with { World = session.World with { Simulation = session.World.Simulation with { NextUnitId = 1 } } };
        foreach (var invalid in new[] { scheduled with { RallyUnitIds = [] }, scheduled with { RallyUnitIds = [1] },
            scheduled with { RallyUnitIds = [0, 0] }, scheduled with { Pending = [] } })
            Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() => Read(invalid)).Failure);
        scheduled = scheduled with { Reserves = [new(1, 5000, 4)] };
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() =>
            Read(scheduled with { Reserves = [new(1, 5000, 2)] })).Failure);
        var encoded = SaveService.Encode(Read(scheduled));
        var restored = SaveService.Decode(encoded, content);
        Assert.Equal(encoded, SaveService.Encode(restored));
        var saved = Assert.Single(restored.Ai.Campaigns);
        Assert.Equal(departure.DepartureDay, Assert.Single(saved.Pending).DepartureDay);
        Assert.Equal(Assert.Single(scheduled.Reserves), Assert.Single(saved.Reserves));
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() =>
            Read(scheduled with { Pending = [departure, departure] })).Failure);
        var needs = campaign.Preparation!;
        var large = campaign with { Preparation = needs with { RequiredStaff = 13 } };
        Assert.Equal(large, Assert.Single(Read(large).Ai.Campaigns));
        foreach (var invalid in new[] { needs with { RecruitUntil = 30001 }, needs with { Mustered = 30001 },
            needs with { RequiredStaff = 0 }, needs with { RequiredStaff = session.World.Officers.Count + 1 },
            needs with { Staffed = 4 }, needs with { Morale = 91 } })
            Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() =>
                Read(campaign with { Preparation = invalid })).Failure);
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() => Read(campaign, campaign)).Failure);
        Assert.Equal(SaveFailure.InvalidFormat, Assert.Throws<SaveException>(() =>
            Read(campaign with { Phase = (CampaignPhase)999 })).Failure);
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() =>
            Read(campaign with { TargetId = campaign.BaseId })).Failure);
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() =>
            Read(campaign with { Phase = CampaignPhase.Regrouping })).Failure);
        Assert.Equal(SaveFailure.InvalidState, Assert.Throws<SaveException>(() =>
            Read(campaign with { ProgressDay = campaign.ProgressDay + 10 })).Failure);
    }

    [Theory]
    [InlineData(95, 20000u, false, false)]
    [InlineData(75, 20000u, false, true)]
    [InlineData(95, 8000u, false, true)]
    [InlineData(95, 8001u, false, false)]
    [InlineData(95, 8911u, true, true)]
    [InlineData(89, 8911u, false, true)]
    [InlineData(95, 20000u, true, true)]
    public void CampaignsReviewCapturedCitiesBeforeSelectingAnyWork(int morale, uint troops, bool threatened, bool keep)
    {
        var h = new Harness(Fixture(), w => threatened ? EnemyArmy(w) : w);
        var world = h.Engine.Snapshot;
        world = world with { Settlements = world.Settlements.Select(s => s.Id == 1
            ? s with { Soldiers = troops, Morale = morale } : s).ToArray() };
        var secured = new Campaign(1, 1, 1, 2, 1, 1, CampaignPhase.Securing, null, world.Clock.DayNumber);
        var state = h.State with { Campaigns = [secured], PreparedClock = null };
        var next = StrategyPlanner.PrepareGlobal(world, state);
        Assert.Equal(keep, !next.Campaigns.IsEmpty);
        Assert.Equal(world.Clock, next.PreparedClock);
    }

    [Fact]
    public void CampaignsDropAnAbortedAssaultBeforeItCanSetTheNextStrategy()
    {
        var h = new Harness(Fixture());
        var w = h.Engine.Snapshot;
        var plan = new Campaign(1, 1, 2, 2, 2, 1, CampaignPhase.Advancing, null, w.Clock.DayNumber);
        var state = h.State with { Campaigns = [plan], PreparedClock = null };
        Assert.Empty(StrategyPlanner.PrepareGlobal(w, state).Campaigns);
        Assert.True(h.Run(AiWork.Attack, 1).Submitted > 0);
        Assert.Single(StrategyPlanner.PrepareGlobal(h.Engine.Snapshot, state).Campaigns);
    }

    [Fact]
    public void ATemporaryEngagementPreservesTheCampaignUntilAForcedReturn()
    {
        var h = new Harness(Fixture(3));
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        var world = h.Engine.Snapshot;
        var field = Assert.Single(world.Units);
        var state = h.State.WithCampaigns(1, h.Military.Campaigns);
        var contact = world with
        {
            Units = [field with { ContactTarget = new(900, false), HasEnteredDailyCycle = true, CommandedThisXun = false },
                new(900, 2, new(30, 7), 9000) { FormationId = 400, Morale = 80 }],
            Simulation = world.Simulation with { NextUnitId = 901 }
        };
        var next = StrategyPlanner.PrepareGlobal(contact, state);
        var ongoing = Assert.Single(next.Campaigns);
        Assert.Equal(2, ongoing.TargetId);
        Assert.Equal(CampaignPhase.Advancing, ongoing.Phase);
        var routed = contact with { Units = [field with { Condition = UnitCondition.Routed, ConditionDaysRemaining = 1 }] };
        Assert.Empty(StrategyPlanner.PrepareGlobal(routed, state).Campaigns);
    }

    [Fact]
    public void CampaignsInProgressSurviveRepeatedPublicSaveAndAdvance()
    {
        var basis = Fixture();
        var content = basis with
        {
            Military = basis.Military! with { Formations = basis.Military.Formations.Select(f =>
                f with { MovementBudget = 2 }).ToImmutableArray() }
        };
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic);
        bool observed = false;
        for (int i = 0; i < 8; i++)
        {
            var restored = SaveService.Decode(SaveService.Encode(session), content);
            observed |= restored.Ai.Campaigns.Any(c => c.ForceId == 1 && c.ObjectiveId == 2 &&
                c.Phase == CampaignPhase.Advancing);
            var events = session.AdvanceXun().Events;
            EventAssert.Equal(events, restored.AdvanceXun().Events);
            StateAssert.Equal(session.Capture(), restored.Capture());
            if (session.Snapshot.Simulation.Boundary == SimulationBoundary.Terminal) break;
        }
        Assert.True(observed);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, false, false, true, false, true)]
    [InlineData(true, false, false, true, false, true)]
    public void CampaignsCanSaveTheMainArmyForAFundableCityInsteadOfRaidingAnOutpost(
        bool donor, bool ordered, bool stalled, bool wait, bool vacant = false, bool recovery = false)
    {
        var basis = RearSupply();
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s with
                { Soldiers = s.Id == 1 ? 30000u : s.Id == 2 ? 25000u : donor ? 100000u : 9000u,
                    Wounded = recovery && s.Id == 1 ? 10000u : 0u }),
                basis.Settlements[1] with
                {
                    Id = 4, Kind = vacant ? SettlementKind.City : SettlementKind.Facility, X = 6, Y = 2,
                    OwnerId = vacant ? null : 2, CorpsId = vacant ? null : 2, Soldiers = vacant ? 0u : 1000u, Morale = vacant ? 0 : 100
                }],
            RegionCityIds = new(basis.RegionCityIds) { [4] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "outpost" },
            Military = basis.Military! with
            {
                Places = [.. basis.Military.Places.Select(p => p.Id == 1 && recovery ? p with { WoundedRecovery = 25 } : p),
                    basis.Military.Places[1] with { Id = 4, Position = new(32, 12) }],
                RegionIds = basis.Military.RegionIds.SetItem(46, 4)
            },
            AiPolicy = basis.AiPolicy.Without(AiWork.Recruit) with
            {
                Military = basis.AiPolicy.Military with { FrontierCityReserve = 30000 }
            }
        };
        var h = new Harness(content);
        var state = h.State;
        if (stalled)
            state = state.WithCampaigns(1, [new(1, 1, 2, 2, 2, 1, CampaignPhase.Preparing, new(36251, 3, 30000, 3, 90),
                h.Engine.Snapshot.Clock.DayNumber - 40)]);
        var strategy = ordered ? new AiCorpsState(1, TargetSettlementId: 4) : state.Corps[0];
        var report = h.Military.Run(AiWork.Attack, 1, state, strategy);
        Assert.Equal(0, report.Rejected);
        if (!wait)
        {
            Assert.Equal(4, h.SingleDeployment().Order.SettlementId);
            return;
        }
        Assert.Empty(h.Commands);
        var plan = Assert.Single(h.Military.Campaigns);
        Assert.Equal(2, plan.ObjectiveId);
        Assert.Equal(1, plan.BaseId);
        var next = state.WithCampaigns(1, [plan]);
        if (recovery)
        {
            Assert.Equal(30000u, plan.Preparation!.Mustered);
            Assert.Equal(0u, plan.Preparation.RecruitUntil);
            Assert.InRange(plan.Preparation.RequiredGarrison, 30001u, 37000u);
            Assert.Equal(0, h.Military.Run(AiWork.Transport, 1, next, strategy).Submitted);
            return;
        }
        Assert.Equal(1, h.Military.Run(AiWork.Transport, 1, next, strategy).Submitted);
        var convoy = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(1, convoy.DestinationId);
        Assert.Equal(Math.Max(plan.Preparation!.RequiredGarrison, content.AiPolicy.Military.FrontierCityReserve) - 30000, convoy.Soldiers);
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(1, 1)]
    public void CampaignsUseOnlyTimelyCommitmentsToStopAFasterAttack(int movement, int expected)
    {
        var basis = Fixture();
        var map = basis.Military!;
        var content = basis with { Military = map with
        {
            Formations = [.. map.Formations, map.Formations[0] with { Id = 401, MovementBudget = movement }]
        } };
        var h = new Harness(content, w => w with
        {
            Units = [new(900, 1, new(22, 7), 20000)
            {
                FormationId = 401, ServicePlaceId = 1, HasEnteredDailyCycle = true, Morale = 100,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2)
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(expected, h.Run(AiWork.Attack, 1).Submitted);
    }

    private static ScenarioInitialState ExposedFront(int personality = 3, bool aggressive = false)
    {
        var basis = SeparateFronts();
        return basis with
        {
            Officers = [.. basis.Officers.Select(o => o.State.Id == 1
                ? o with { State = o.State with { Personality = personality } } : o),
                .. Enumerable.Range(101, 4).Select(id => new OfficerInitialState($"enemy.{id}",
                    basis.Officers[^1].State with { Id = id, Status = OfficerStatus.Serving }))],
            Settlements = basis.Settlements.Select(p => p.Id == 1 ? p with { Soldiers = 25000 } :
                p.Id == 2 ? p with { Soldiers = 85000 } : p).ToArray(),
            CityConnections = [.. basis.CityConnections, new(1, 3), new(3, 1)],
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { AggressiveRulerIds = aggressive ? [1] : [] } }
        };
    }

    [Theory]
    [InlineData(3, false, 5, true)]
    [InlineData(3, true, 5, false)]
    [InlineData(0, false, 5, false)]
    [InlineData(3, false, 1, false)]
    [InlineData(3, false, 2, false)]
    public void DifferentLeadersWeighTheSameOpportunityAgainstAnExposedNeighbor(
        int personality, bool aggressive, int residents, bool hold)
    {
        var basis = ExposedFront(personality, aggressive);
        var h = new Harness(basis with { Officers = basis.Officers.Where(o => o.State.Id < 100 + residents).ToArray() });
        var report = h.Run(AiWork.Attack);
        Assert.Equal(0, report.Rejected);
        if (hold)
        {
            var focus = h.Military.Defenses.First();
            Assert.Equal(1, focus.PlaceId);
            Assert.Equal(2, focus.ThreatId);
            Assert.Equal(20000, focus.Shortage);
            Assert.Equal(3, focus.ReserveId);
            Assert.Equal(10000, focus.Reserve);
            Assert.DoesNotContain(h.Commands.OfType<DeployUnitCommand>(), c => c.Order.SettlementId == 4);
        }
        else
        {
            Assert.Empty(h.Military.Defenses);
            Assert.Contains(h.Commands.OfType<DeployUnitCommand>(), c => c.SettlementId == 3 && c.Order.SettlementId == 4);
        }
    }

    [Fact]
    public void AnApproachingArmyOutranksALargerPotentialThreat()
    {
        var basis = ExposedFront();
        var h = new Harness(basis with { Settlements = basis.Settlements.Select(p =>
            p.Id == 3 ? p with { Soldiers = 4000 } : p).ToArray() }, world =>
        {
            var invasion = EnemyArmy(world, target: 3);
            return invasion with
            {
                Officers = [.. invasion.Officers, invasion.Officers.Single(o => o.Id == 101) with { Id = 105 }],
                Units = [invasion.Units[0] with { Position = new(37, 67), ServicePlaceId = 4 }]
            };
        });
        h.Run(AiWork.Attack);
        var focus = h.Military.Defenses.First();
        Assert.Equal(3, focus.PlaceId);
        Assert.True(focus.Attacked);
        Assert.True(focus.Shortage > 0);
    }

    [Theory]
    [InlineData(false, true, 3)]
    [InlineData(true, true, 4)]
    [InlineData(true, false, 3)]
    public void AForceWithTheMeansToDefendAPortPrefersItToAnEquivalentOutpost(
        bool equipped, bool harbor, int target)
    {
        var basis = Fixture();
        var map = basis.Military!;
        var site = basis.Settlements[1] with { Kind = SettlementKind.Facility, X = 6, Y = 0 };
        var content = basis with
        {
            Forces = basis.Forces.Select(f => equipped && f.Id == 1 ? f with { ProvidedTactics = [7000] } : f).ToArray(),
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { Soldiers = 160000 },
                site with { Id = 3 }, site with { Id = 4, Y = 2, Soldiers = 2000 }],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 1, [4] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "post", [4] = "port" },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with { HarborReliefTacticId = 7000 } },
            Military = map with
            {
                Places = [.. map.Places.Select(p => p with { FacilityTypeId = 700 }),
                    map.Places[1] with { Id = 3, Position = new(32, 2), FacilityTypeId = 700 },
                    map.Places[1] with { Id = 4, Position = new(32, 12), FacilityTypeId = 701 }],
                Facilities = [new(700, 1000, 100, new(1, 1), 0, true, true, true, 30000, null, null, null, []),
                    new(701, 1000, 100, new(1, 1), 0, true, true, true, 30000, null, null, null, []) { IsHarbor = harbor }],
                Tactics = [new(7000, 2, TacticEffect.Martial, 20, 1, 0, true, true, [400])],
                RegionIds = map.RegionIds.SetItem(6, 3).SetItem(46, 4)
            }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Attack, 1).Submitted);
        Assert.Equal(target, h.SingleDeployment().Order.SettlementId);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(10, 2)]
    [InlineData(20, null)]
    [InlineData(420, null)]
    public void AnIdleAssemblyLosesItsPreferredEnemyButKeepsAChanceToRecruitAndReplan(
        int idleDays, int? expected)
    {
        var content = SplitTransportFixture();
        var h = new Harness(content);
        var world = h.Engine.Snapshot;
        var command = world.Corps.Single(c => c.Id == 1);
        var state = h.State with
        {
            Corps = [new(1)],
            Campaigns = [new(1, 1, 2, 2, 2, 1, CampaignPhase.Preparing, new(20000, 2, 10574, 2, 90), world.Clock.DayNumber - idleDays)]
        };
        var preference = StrategyPlanner.PrepareCorps(world, command, state, new(content, new(content.Military!), world),
            new AiRandom(_ => throw new InvalidOperationException("A plan should reach its review.")));
        Assert.Equal(expected, preference.TargetForceId);
        Assert.Equal(expected.HasValue ? AiTargetSource.Campaign : (AiTargetSource?)null, preference.Source);
        var batch = CorpsSchedule.Order(true, false, () => false).ToArray();
        Assert.Contains(AiWork.Attack, batch);
        Assert.Contains(AiWork.Recruit, batch);
        Assert.Contains(AiWork.Transport, batch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProfitableSecondFrontMayUseOnlyTheOfficersLeftAfterReservingAColumn(bool extraCommander)
    {
        var basis = ExposedFront();
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(p => p.Id == 3 ? p with { Soldiers = 40000 } : p).ToArray(),
            Officers = basis.Officers.Select(o => extraCommander && o.State.Id == 8
                ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray()
        });
        var report = h.Run(AiWork.Attack);
        Assert.Equal(0, report.Rejected);
        var defense = h.Military.Defenses.First();
        Assert.Equal(3, defense.ReserveId);
        int commander = Assert.IsType<int>(defense.CommanderId);
        var orders = h.Commands.OfType<DeployUnitCommand>().Where(c => c.SettlementId == 3).ToArray();
        Assert.Equal(extraCommander ? 1 : 0, orders.Length);
        Assert.All(orders, order =>
        {
            Assert.Equal(4, order.Order.SettlementId);
            Assert.DoesNotContain(commander, order.OfficerIds);
        });
        var world = h.Engine.Snapshot;
        Assert.Equal(3, world.Officers.Single(o => o.Id == commander).SettlementId);
        Assert.True(world.Officers.Count(o => o.IsServing && o.SettlementId == 3 && o.UnitId is null) >= 2);
        Assert.True(world.Settlements.Single(p => p.Id == 3).Soldiers >= 10000 + defense.Reserve);
    }

    [Fact]
    public void ANewFootholdTrainsWhileAnotherFrontAssemblesAndResumesTheOriginalAssault()
    {
        var basis = SeparateFronts();
        var content = basis with { Settlements = basis.Settlements.Select(p =>
            p.Id == 1 ? p with { Soldiers = 15000 } : p.Id == 3 ? p with { Morale = 87 } : p).ToArray() };
        var h = new Harness(content);
        var campaign = new Campaign(1, 1, 4, 2, 4, 3, CampaignPhase.Regrouping,
            null, h.Engine.Snapshot.Clock.DayNumber);
        var previous = h.State.WithCampaigns(1, [campaign]);
        var state = StrategyPlanner.PrepareGlobal(h.Engine.Snapshot, previous);
        var result = h.Military.Run(AiWork.Attack, 1, state, state.Corps[0]);
        Assert.Equal(0, result.Submitted);
        Assert.Contains(campaign, h.Military.Campaigns);
        Assert.Contains(h.Military.Campaigns, c => c.BaseId == 1 && c.ObjectiveId == 2 &&
            c.Phase == CampaignPhase.Preparing);
        var trained = new Harness(content, world => world with
        {
            Settlements = world.Settlements.Select(p => p.Id == 3 ? p with { Morale = 91 } : p).ToArray()
        });
        var next = StrategyPlanner.PrepareGlobal(trained.Engine.Snapshot, previous.WithCampaigns(1, h.Military.Campaigns));
        Assert.Contains(next.Campaigns, c => c.BaseId == 3 && c.Phase == CampaignPhase.Preparing);
        Assert.Equal(1, trained.Military.Run(AiWork.Attack, 1, next, next.Corps[0]).Submitted);
        var order = trained.SingleDeployment();
        Assert.Equal(3, order.SettlementId);
        Assert.Equal(4, order.Order.SettlementId);
    }

    [Theory]
    [InlineData(40, 1)]
    [InlineData(100, 0)]
    public void ACorpsReservesOnlyForNeighborsThatCanActuallyMobilize(int morale, int attacks)
    {
        var basis = ExposedFront();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Morale = morale } :
                s.Id == 1 ? s with { Morale = 60 } : s).ToArray(),
            CityConnections = [.. basis.CityConnections, new(3, 2), new(2, 3)],
            Military = basis.Military! with { TerrainIds = Enumerable.Repeat(0, 320).ToImmutableArray() }
        };
        var h = new Harness(content);
        h.Run(AiWork.Attack);
        Assert.Equal(attacks, h.Commands.OfType<DeployUnitCommand>()
            .Count(c => c.SettlementId == 3 && c.Order.SettlementId == 4));
    }
}
