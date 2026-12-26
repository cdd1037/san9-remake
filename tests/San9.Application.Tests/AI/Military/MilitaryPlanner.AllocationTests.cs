using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.AI.Military;
using San9.Application.Diagnostics;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static List<AiWorkReport> PlanTurn(Harness h, ScenarioInitialState content, List<DomainEvent> events,
        AttackDiagnostics? trace = null, AiState? state = null)
    {
        var definition = new ScenarioSessionDefinition(content);
        List<AiWorkReport> reports = [];
        AiTurnRunner.Run(h.Engine, definition, h.Engine.Snapshot.Simulation.Controls[0], state ?? AiState.Create(content),
            events, reports, new(content, definition.MilitaryRules) { Diagnostics = trace });
        return reports;
    }

    [Theory]
    [InlineData(49, 51)]
    [InlineData(50, 51)]
    [InlineData(51, 51)]
    [InlineData(51, 50)]
    [InlineData(51, 49)]
    public void CorpsAveragesDoNotCloseAnOtherwiseReadyFront(int economy, int readiness)
    {
        var basis = MilitaryScenario.WithRequester(Fixture(2));
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id != 1 ? s : s with
            {
                Commerce = economy, Cultivation = economy, PublicOrder = 10 * economy, MaxCommerce = 100, MaxCultivation = 100,
                Morale = 90, Durability = 2 * readiness - 90, MaxDurability = 100
            }).ToArray()
        };
        var h = new Harness(content, automaticContext: true);
        var reports = PlanTurn(h, content, []);
        var attack = Assert.Single(reports, r => r.Work == AiWork.Attack);
        Assert.Equal(1, attack.Submitted);
        Assert.Equal(AiWorkOutcome.Accepted, attack.Outcome);
        Assert.Equal(AiWorkEnd.Completed, attack.End);
        Assert.Equal(2, Assert.Single(h.Engine.Snapshot.Units).Order?.SettlementId);
        Assert.Contains(reports, r => r.Work == AiWork.Commerce);
        Assert.Contains(reports, r => r.Work == AiWork.Repair);
    }

    [Theory]
    [InlineData(2, 1000, true)]
    [InlineData(3, -1000, true)]
    [InlineData(2, -1000, false)]
    public void TradeProtectsTheSortieUnlessItNeedsTheCrewToFeedTheGarrison(int officers, int surplus, bool attack)
    {
        var basis = Fixture(officers);
        var content = basis with
        {
            AiPolicy = basis.AiPolicy with { WorkRules = basis.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key,
                p => p.Value with { Enabled = p.Key is AiWork.Attack or AiWork.Trade }) }
        };
        var h = new Harness(content, w =>
        {
            long demand = EconomicAccount.Capture(w, 1, new Dictionary<int, int>(), CompanionSettings.Default).RationDemand;
            return w with
            {
                Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { MerchantPresent = true } : s).ToArray(),
                Corps = w.Corps.Select(c => c.Id == 1 ? c with
                    { Treasury = c.Treasury with { Food = checked((uint)(demand + surplus)) } } : c).ToArray()
            };
        }, automaticContext: true);
        List<DomainEvent> events = [];
        var reports = PlanTurn(h, content, events);
        var trade = Assert.Single(events.OfType<FoodTradeCompletedEvent>());
        var train = Assert.Single(reports, r => r.Work == AiWork.Train);
        Assert.Equal(AiWorkEnd.Disabled, train.End);
        Assert.Equal(AiWorkOutcome.Skipped, train.Outcome);
        Assert.Single(trade.OfficerIds);
        Assert.Equal(surplus < 0, reports.FindIndex(r => r.Work == AiWork.Trade) < reports.FindIndex(r => r.Work == AiWork.Attack));
        Assert.Equal(attack ? 1 : 0, Assert.Single(reports, r => r.Work == AiWork.Attack).Submitted);
        if (attack)
        {
            var unit = Assert.Single(events.OfType<UnitDeployedEvent>());
            Assert.Empty(unit.OfficerIds.Intersect(trade.OfficerIds));
        }
        else Assert.Empty(h.Engine.Snapshot.Units);
    }

    [Theory]
    [InlineData(100, 0, 0, AiWork.Attack)]
    [InlineData(89, 0, 0, AiWork.FulfillRequest)]
    [InlineData(70, 10000, 0, AiWork.FulfillRequest)]
    [InlineData(69, 0, 0, null)]
    [InlineData(89, 0, 10000, null)]
    public void OffensiveWorkSharesSelectionButKeepsItsOwnCalendarAndQuota(int morale, int attackWait,
        int requestWait, AiWork? expected)
    {
        var basis = MilitaryScenario.WithRequester(Fixture());
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Morale = morale } : s).ToArray(),
            AiPolicy = basis.AiPolicy with
            {
                WorkRules = basis.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Value with
                {
                    OpeningWaitDays = p.Key switch
                    {
                        AiWork.Attack => attackWait,
                        AiWork.FulfillRequest => requestWait,
                        _ => 10000
                    },
                    MaximumAttempts = 1
                })
            }
        };
        var h = new Harness(content, w => MilitaryScenario.WithPromise(w), automaticContext: true);
        var trace = new AttackDiagnostics(1);
        var reports = PlanTurn(h, content, [], trace, h.State);
        var attack = Assert.Single(reports, r => r.Work == AiWork.Attack);
        var request = Assert.Single(reports, r => r.Work == AiWork.FulfillRequest);
        Assert.Equal(attackWait != 0, attack.End == AiWorkEnd.Calendar);
        Assert.Equal(requestWait != 0, request.End == AiWorkEnd.Calendar);
        Assert.Equal(expected == AiWork.Attack ? 1 : 0, attack.Attempts);
        Assert.Equal(expected == AiWork.FulfillRequest ? 1 : 0, request.Attempts);
        if (requestWait != 0) Assert.Empty(trace.Requests);
        else Assert.Equal(expected switch
        {
            AiWork.Attack => RequestAssessment.CampaignAttempted,
            AiWork.FulfillRequest => RequestAssessment.Dispatched,
            _ => RequestAssessment.Uncovered
        }, Assert.Single(trace.Requests).Assessment);
        if (expected is null) Assert.Empty(trace.Submissions);
        else
        {
            var command = Assert.Single(trace.Submissions);
            Assert.True(command.Accepted);
            Assert.Equal(expected, command.Work);
            Assert.Equal(2, command.Command.Order.SettlementId);
        }
    }

    [Fact]
    public void RefusedAttackCannotBeRetriedAsFulfillment()
    {
        var trace = new AttackDiagnostics(1);
        var h = new Harness(MilitaryScenario.WithRequester(Fixture()), w => MilitaryScenario.WithPromise(w),
            reject: true, diagnostics: trace);
        var attack = h.Military.Run(AiWork.Attack, 1, h.State, h.State.Corps[0], requestAttempts: 2);
        Assert.Equal(1, attack.Rejected);
        Assert.Equal(AiWorkOutcome.Rejected, attack.Outcome);
        Assert.Equal(AiWorkEnd.AttemptsExhausted, attack.End);
        Assert.Equal(0, h.Military.PairedReport!.Attempts);
        Assert.Equal(AiWorkOutcome.NoAttempt, h.Military.PairedReport.Outcome);
        Assert.Equal(AiWork.Attack, Assert.Single(trace.Submissions).Work);
        Assert.Equal(RequestAssessment.CampaignAttempted, Assert.Single(trace.Requests).Assessment);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 0)]
    public void AChildResumesTheForcesRemainingSourcesAfterRootRefusals(int refusals, int submitted)
    {
        var basis = MilitaryScenario.WithRequester(Fixture());
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 4, X = 5, Y = 2 },
                basis.Settlements[0] with { Id = 5, X = 7, CorpsId = 4 }],
            Officers = basis.Officers.Select(p => p.State.Id is >= 5 and <= 12 ? p with
            {
                State = p.State with { SettlementId = p.State.Id < 9 ? 4 : 5,
                    Status = p.State.Id == 9 ? OfficerStatus.Governor : OfficerStatus.Serving }
            } : p).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [4] = 4, [5] = 5 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "root", [5] = "child" },
            Information = basis.Information with { Corps = [.. basis.Information.Corps, new(4, 1, 9, new(100000, 100000))] },
            Military = basis.Military! with { Places = basis.Military.Places.Add(new(4, new(27, 12), new(1, 1)))
                .Add(new(5, new(37, 7), new(1, 1))) },
            AiPolicy = basis.AiPolicy with { WorkRules = basis.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key,
                p => p.Key == AiWork.FulfillRequest ? p.Value : p.Value with { OpeningWaitDays = 10000 }) }
        };
        var h = new Harness(content, w => MilitaryScenario.WithPromise(w), reject: true, automaticContext: true);
        Assert.Equal(refusals, h.Run(AiWork.FulfillRequest, refusals).Rejected);
        var seat = h.Engine.Snapshot.Simulation.Controls[0];
        var state = h.State with
        {
            Continuation = new(seat, [4], 0, false, 0, ImmutableDictionary<int, long>.Empty, null)
                { RequestAllocation = h.Military.RequestAllocation }
        };
        var reports = PlanTurn(h, content, [], state: state);
        Assert.Equal(submitted, Assert.Single(reports, r => r.Work == AiWork.FulfillRequest).Submitted);
        Assert.All(h.Engine.Snapshot.Units, u => Assert.Equal(5, u.ServicePlaceId));
    }

    [Theory]
    [InlineData(UnitCondition.Normal, 0, StrikeAssessment.Timely, 0)]
    [InlineData(UnitCondition.Confused, 0, StrikeAssessment.Unavailable, 1)]
    [InlineData(UnitCondition.Normal, 9, StrikeAssessment.TooLate, 1)]
    public void ADelayedOrIncapacitatedColumnDoesNotHideAReachablePromise(UnitCondition condition, int delay,
        StrikeAssessment assessment, int expected)
    {
        var trace = new AttackDiagnostics(1);
        var unit = SiegeColumn(900, 2, 27, 5000) with { Condition = condition, DepartureDaysRemaining = delay,
            ConditionDaysRemaining = condition == UnitCondition.Normal ? 0 : 1 };
        var h = new Harness(MilitaryScenario.WithRequester(Fixture()), w =>
            MilitaryScenario.WithUnits(MilitaryScenario.WithPromise(w, 1), unit), diagnostics: trace);
        Assert.Equal(expected, h.Run(AiWork.FulfillRequest).Submitted);
        var review = Assert.Single(trace.Requests);
        Assert.Equal(10, review.ExpiryDay);
        Assert.Equal(assessment, Assert.Single(review.Columns).Assessment);
    }

    [Theory]
    [InlineData(1, 100000, AttackAssessment.TooLate)]
    [InlineData(19, 0, AttackAssessment.InsufficientSupply)]
    public void ARequestCannotIgnoreTheActualRouteOrRations(int remaining, uint food, AttackAssessment reason)
    {
        var basis = MilitaryScenario.WithRequester(Fixture());
        var content = basis with
        {
            Military = basis.Military! with { Formations = basis.Military.Formations
                .Select(f => f with { MovementBudget = 1 }).ToImmutableArray() },
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c =>
                c.Id == 1 ? c with { Treasury = c.Treasury with { Food = food } } : c).ToArray() }
        };
        var trace = new AttackDiagnostics(1);
        var h = new Harness(content, w => MilitaryScenario.WithPromise(w, remaining), diagnostics: trace);
        var before = h.Engine.Snapshot;
        Assert.Equal(0, h.Run(AiWork.FulfillRequest).Submitted);
        Assert.Equal(reason, Assert.Single(trace.Candidates).Assessment);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void OnlyTheRequestedForcesTimelyAttackCoversThePromise(bool city, bool own)
    {
        var content = MilitaryScenario.WithRequester(Fixture());
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 2 ? s with
                { Kind = city ? SettlementKind.City : SettlementKind.Facility, MerchantPresenceChance = 0 } : s).ToArray(),
            RegionCityIds = new(content.RegionCityIds) { [2] = city ? 2 : 1 },
            CityConnections = city ? content.CityConnections : []
        };
        var trace = new AttackDiagnostics(1);
        var h = new Harness(content, w => w with
        {
            Units = [new(900, own ? 1 : 3, new(27, 7), 10000) { FormationId = 400, ServicePlaceId = 1,
                HasEnteredDailyCycle = false, Order = new(MilitaryOrderKind.AttackSettlement, null, 2) }],
            Simulation = w.Simulation with { NextUnitId = 901, AttackRequests = [new(1, 3, 2, 2, 19)] }
        }, diagnostics: trace);

        Assert.Equal(own ? 0 : 1, h.Run(AiWork.FulfillRequest, 1).Submitted);
        var review = Assert.Single(trace.Requests);
        Assert.Equal(own ? RequestAssessment.Covered : RequestAssessment.Dispatched, review.Assessment);
        if (own)
        {
            Assert.Empty(h.Commands);
            Assert.Equal(StrikeAssessment.Timely, Assert.Single(review.Columns).Assessment);
        }
        else Assert.Empty(review.Columns);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(true, true, 5)]
    public void FulfillmentFiltersHostileBuildingsBeforeAllocatingSources(bool blocked, bool alternative, int sourceId)
    {
        var content = MilitaryScenario.WithRequester(Fixture());
        content = content with
        {
            Settlements = [.. content.Settlements,
                content.Settlements[1] with { Id = 4, X = 7, OwnerId = blocked ? 2 : 1, Soldiers = 0, Morale = 0 }],
            RegionCityIds = new(content.RegionCityIds) { [4] = 2 },
            RegionNameKeys = new(content.RegionNameKeys) { [4] = "blocker" },
            Military = content.Military! with
            {
                Terrains = [new(0, 1, null), new(1, null, null)],
                TerrainIds = Enumerable.Range(0, 60).Select(i => i / 20 == 1 ? 0 : 1).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 6 ? 1 : i % 20 < 9 ? 4 : i % 20 < 16 ? 2 : 3)).ToImmutableArray(),
                Places = content.Military.Places.Add(new(4, new(37, 7), new(1, 1)))
            }
        };
        if (alternative)
            content = content with
            {
                Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 5, X = 11, Soldiers = 50000 }],
                Officers = content.Officers.Select(p => p.State.Id is >= 7 and <= 12
                    ? p with { State = p.State with { SettlementId = 5 } } : p).ToArray(),
                RegionCityIds = new(content.RegionCityIds) { [5] = 1 },
                RegionNameKeys = new(content.RegionNameKeys) { [5] = "alternative" },
                Military = content.Military with { Places = content.Military.Places.Add(new(5, new(57, 7), new(1, 1))) }
            };
        var trace = new AttackDiagnostics(1);
        var h = new Harness(content, w => MilitaryScenario.WithPromise(w), diagnostics: trace);
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.FulfillRequest, 1);
        Assert.Equal(sourceId == 0 ? 0 : 1, report.Submitted);
        Assert.Equal(report.Submitted, trace.Submissions.Count);
        Assert.NotEmpty(trace.Candidates);
        Assert.All(trace.Candidates, c => Assert.Equal(3, c.Request?.RequesterForceId));
        if (sourceId == 0)
        {
            Assert.Equal(0, report.Attempts);
            Assert.Empty(h.Commands);
            StateAssert.Equal(before, h.Engine.Snapshot);
        }
        else
        {
            var command = h.SingleDeployment();
            Assert.Equal(sourceId, command.SettlementId);
            var sent = Assert.Single(trace.Submissions);
            Assert.Equal(AiWork.FulfillRequest, sent.Work);
            Assert.True(sent.Accepted);
            Assert.Equal(command, sent.Command);
            var selected = Assert.Single(trace.Candidates, c => c.Assessment == AttackAssessment.Accepted);
            Assert.Equal(sourceId, selected.HomeId);
            Assert.NotNull(selected.Forecast);
            Assert.Equal(RequestAssessment.Dispatched, Assert.Single(trace.Requests).Assessment);
            Assert.Equal(2, command.Order.SettlementId);
        }
    }

    [Fact]
    public void RepeatedSourceAllocationsReadActualPeopleAndFundsAfterEachSubmission()
    {
        // Isolate the exact 200% allocation boundary from the commander's situational adjustment.
        var basis = WaveFixture(20, 15000, personality: 1);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Durability = 200, MaxDurability = 200 } : s).ToArray(),
            Officers = basis.Officers.Select(p => p.State.Id == 1
                ? p with { State = p.State with { BaseAbilities = new(90, 0, 70, 0) } } : p).ToArray()
        };
        var h = new Harness(content);
        h.Run(AiWork.Attack);
        var commands = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal([20000u, 10000u], commands.Select(c => c.Soldiers)); // Exact demand needs no extra team.
        Assert.All(commands, c => Assert.Equal(1, c.SettlementId));
        Assert.Equal(commands.SelectMany(c => c.OfficerIds).Count(), commands.SelectMany(c => c.OfficerIds).Distinct().Count());
        Assert.Equal(60000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(true, 9999, false)]
    [InlineData(true, 10000, true)]
    [InlineData(true, 10001, true)]
    [InlineData(false, 4999, false)]
    [InlineData(false, 5000, true)]
    [InlineData(false, 5001, true)]
    public void FinalCapacityCannotBypassTheSourceMinimum(bool city, uint capacity, bool expected)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 && !city ? s with { Kind = SettlementKind.Facility } : s).ToArray(),
            RegionCityIds = city ? content.RegionCityIds : new() { [1] = 2, [2] = 2 },
            CityConnections = city ? content.CityConnections : [],
            Military = content.Military! with { Formations = content.Military.Formations.Select(f =>
                f.Id == 400 ? f with { SoldierCapacity = capacity } : f).ToImmutableArray() }
        };
        var h = new Harness(content);
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Attack).Submitted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, 1000)]
    [InlineData(false, 1000)]
    [InlineData(false, 15000, false)]
    [InlineData(true, 15000, false)]
    [InlineData(true, 1000, false)]
    [InlineData(false, 1000, false)]
    public void FulfillmentUsesAnotherSourceOnlyAfterRefusal(bool refuseFirst, uint targetSoldiers = 15000, bool visible = true)
    {
        var content = Fixture(20);
        content = content with
        {
            Forces = content.Forces.Append(new(3, "requester", 3, 50) { LeaderId = 101 }).ToArray(),
            Settlements = content.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = targetSoldiers } : s)
                .Append(content.Settlements[0] with { Id = 3, X = 3 }).Append(content.Settlements[1] with { Id = 4, X = 17, OwnerId = 3 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id is >= 11 and <= 20 ? p with { State = p.State with { SettlementId = 3 } } : p)
                .Append(new("requester", new(101, 3, 4, new(30, 30, 30, 30), false) { Status = OfficerStatus.Ruler })).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Append(new(3, 3, 101, new(1000, 1000)) { IsRoot = true }).ToArray() },
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1, [4] = 4 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3", [4] = "region.4" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(17, 7), new(1, 1)))
                .Add(new(4, new(87, 7), new(1, 1))) }
        };
        int submitted = 0;
        var h = new Harness(content, w => w with { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)], OtherForceOrdersVisible = visible } },
            rejectCommand: _ => refuseFirst && submitted++ == 0);
        Assert.Equal(1, h.Run(AiWork.FulfillRequest).Submitted);
        if (targetSoldiers == 1000) Assert.All(h.Commands.Cast<DeployUnitCommand>(), c => Assert.Equal(10000u, c.Soldiers));
        var homes = h.Commands.Cast<DeployUnitCommand>().Select(c => c.SettlementId).ToArray();
        Assert.Equal(refuseFirst ? 2 : 1, homes.Length);
        Assert.Distinct(homes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(12)]
    public void ReliefCanDefendAnotherCorpsWithoutBorrowingItsSourceTroops(int ruler)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 15000 } : s)
                .Append(content.Settlements[0] with { Id = 3, X = 7, CorpsId = 3, Soldiers = 1000 }).ToArray(),
            Officers = content.Officers.Select(p => p.State.Id == 2 ? p with { State = p.State with
                { SettlementId = 3, Status = OfficerStatus.Governor } } : p.State.OwnerId == 1 ? p with
                { State = p.State with { Status = p.State.Id == ruler ? OfficerStatus.Ruler : OfficerStatus.Serving } } : p).ToArray(),
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { LeaderId = ruler } : f).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c.Id == 1 ? c with { LeaderId = ruler } : c)
                .Append(new(3, 1, 2, new(1000, 1000))).ToArray() },
            CityConnections = content.CityConnections.Add(new(1, 3)).Add(new(3, 1)),
            RegionCityIds = new(content.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(37, 7), new(1, 1))),
                RegionIds = content.Military.RegionIds.Select((id, i) => i % 20 is >= 5 and <= 9 ? (int?)3 : id).ToImmutableArray()
            }
        };
        var h = new Harness(content, w => EnemyArmy(w, target: 3));
        var report = h.Run(AiWork.Deploy, 1);
        Assert.True(report.Submitted == 1, report.ToString());
        var command = h.SingleDeployment();
        Assert.Equal(1, command.SettlementId);
        Assert.Equal(3, command.Order.SettlementId);
        Assert.Equal(MilitaryOrderKind.Return, command.Order.Kind);
        Assert.Equal(5000u, command.Soldiers);
        Assert.Equal(new[] { ruler }, command.OfficerIds);
        Assert.DoesNotContain(2, command.OfficerIds);
        Assert.Equal(1000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SinglePersonPressureReliefUsesNormalTargetAndItsOwnPoliciesWithoutRandom(bool confused)
    {
        var content = Fixture(1);
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 5, Soldiers = 1000 }).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(27, 7), new(1, 1)) { Combat = new(1, 1, 1, 1, 10) }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 2 ? 1 : i % 20 < 10 ? 3 : 2)).ToImmutableArray() }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, target: 3);
            return enemy with { Settlements = enemy.Settlements.Select(s => s.Id == 3
                ? s with { ConfusionDaysRemaining = confused ? 5 : 0 } : s).ToArray() };
        }, _ => throw new InvalidOperationException("Unexpected planning draw"));
        Assert.Equal(confused ? 0 : 1, h.Run(AiWork.Deploy, 1).Submitted);
        if (confused) { Assert.Empty(h.Commands); return; }
        var command = h.SingleDeployment();
        Assert.Single(command.OfficerIds);
        Assert.Equal(10000u, command.Soldiers);
        Assert.Equal(new UnitPolicies(false, false, false, true), command.Policies);
        Assert.Equal(0, command.DepartureDelayDays);
        Assert.Equal(3, command.Order.SettlementId);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public void ReliefDeductsServiceTroopsAndReturningTroopsBeforeDeploying(bool service, bool returning, int deployed)
    {
        var content = Fixture(1);
        content = content with
        {
            AiPolicy = content.AiPolicy with { Advanced = false },
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 5, Soldiers = 1000 }).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 1 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2", [3] = "region.3" },
            Military = content.Military! with
            {
                Places = content.Military.Places.Add(new(3, new(27, 7), new(1, 1)) { Combat = new(1, 1, 1, 1, 10) }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 2 ? 1 : i % 20 < 10 ? 3 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, target: 3);
            return enemy with
            {
                Units = enemy.Units.ToImmutableArray().Add(new(901, 1, new(37, 7), 19000)
                {
                    FormationId = 400, CorpsId = 1, ServicePlaceId = service ? 3 : 1, CommandedThisXun = returning,
                    Order = returning ? new(MilitaryOrderKind.Return, null, 3) : new(MilitaryOrderKind.Move, new(47, 7), null)
                }),
                Simulation = enemy.Simulation with { NextUnitId = 902 }
            };
        }, _ => throw new InvalidOperationException("Relief must not draw planning random"));

        Assert.Equal(deployed, h.Run(AiWork.Deploy, 1).Submitted);
        if (deployed == 0) Assert.Empty(h.Commands);
        else Assert.Equal(3, h.SingleDeployment().Order.SettlementId);
    }
}
