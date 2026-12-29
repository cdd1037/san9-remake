using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.AI.Domestic;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Strategy;

public sealed partial class StrategyActionsTests
{
    private static ScenarioInitialState Fixture()
    {
        var basis = G01ScenarioTests.Fixture();
        OfficerInitialState Opponent(int id, int? home, OfficerStatus status = OfficerStatus.Serving)
        {
            var person = Person(id, 2, home, 30, status);
            return person with { State = person.State with { BaseAbilities = person.State.BaseAbilities with { War = 60 } } };
        }
        return basis with
        {
            Forces = [new(1, "one", 1, 1000) { LeaderId = 1 }, new(2, "two", 2, 0) { LeaderId = 2 },
                new(3, "three", 3, 100) { LeaderId = 3 }],
            Settlements = [basis.Settlements[0] with { Soldiers = 500000, Morale = 100, Durability = 500, MaxDurability = 500 },
                basis.Settlements[1] with { X = 7, Y = 1, Soldiers = 10000, Durability = 500, MaxDurability = 500 },
                basis.Settlements[1] with { Id = 3, OwnerId = 3, X = 13, Y = 1, Soldiers = 20000, NameKey = "three" }],
            Officers = [Person(1, 1, 1, 100, OfficerStatus.Ruler), Person(11, 1, 1, 100), Person(12, 1, 1, 90),
                Opponent(2, 2, OfficerStatus.Ruler), Opponent(4, 2), Person(3, 3, 3, 30, OfficerStatus.Ruler),
                Person(8, 1, null, 70) with { State = Person(8, 1, null, 70).State with { UnitId = 10 } },
                Opponent(9, null) with { State = Opponent(9, null).State with { UnitId = 20 } }],
            Units = [new UnitState(10, 1, new(17, 7), 5000) { FormationId = 400, ServicePlaceId = 1, CommanderId = 8,
                Morale = 60, Order = new(MilitaryOrderKind.Move, new(32, 7), null),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(8, BattleRank.Middle)) },
                new UnitState(20, 2, new(27, 7), 5000) { FormationId = 400, ServicePlaceId = 2, CommanderId = 9,
                Morale = 100, Order = new(MilitaryOrderKind.AttackSettlement, null, 1),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(9, BattleRank.Middle)) }],
            Information = basis.Information with { Corps = [new(1, 1, 1, new(100000, 100000)) { IsRoot = true },
                new(2, 2, 2, new(100000, 100000)) { IsRoot = true }, new(3, 3, 3, new(100000, 100000)) { IsRoot = true }],
                Relations = [new(1, 2, 0), new(1, 3, 80), new(2, 3, 20)] },
            CityConnections = [new(1, 2), new(2, 1), new(2, 3), new(3, 2)],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three" },
            Military = new(20, 3, Enumerable.Repeat(0, 60).ToImmutableArray(), [new(0, 1, null)],
                [new(400, 10, 0, 30000, 5, new(1, 1), TravelMode.Land)
                    { Positions = San9.Tests.FormationTestData.Layout(Enumerable.Repeat(BattleRank.Middle, 5).ToImmutableArray()) }],
                [new(1, new(7, 7), new(1, 1)), new(2, new(37, 7), new(1, 1)), new(3, new(67, 7), new(1, 1))])
                { RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 6 ? 1 : i % 20 < 12 ? 2 : 3)).ToImmutableArray() },
            AiPolicy = AiDefinition.Default with { Advanced = true,
                WorkRules = AiDefinition.Default.WorkRules.ToImmutableDictionary(p => p.Key,
                    p => p.Value with { OpeningWaitDays = 0, PeriodDays = 0 }) }
        };
    }
    private static OfficerInitialState Person(int id, int owner, int? home, int skill, OfficerStatus status = OfficerStatus.Serving) =>
        new($"person.{id}", new OfficerState(id, owner, home, new(skill, skill, skill, skill), false)
            { Status = status, BirthYear = 160, Righteousness = 0 }.WithLoyalty(owner, 80));

    private sealed class Harness
    {
        internal SimulationEngine Engine { get; }
        internal AiState State { get; set; }
        internal StrategyActions Actions { get; }
        internal List<GameCommand> Commands { get; } = [];
        internal Harness(ScenarioInitialState? content = null, Func<WorldSnapshot, WorldSnapshot>? change = null,
            Func<int, int>? draw = null, bool reject = false)
        {
            content ??= Fixture();
            var snapshot = new ScenarioSessionDefinition(content).CreateWorld(42).CreateSnapshot();
            snapshot = snapshot with
            {
                Settlements = snapshot.Settlements.Select(s => s with { Soldiers = content.Settlements.Single(p => p.Id == s.Id).Soldiers }).ToArray(),
                Corps = content.Information.Corps,
                Simulation = snapshot.Simulation with { Boundary = SimulationBoundary.Stable, OtherForceOrdersVisible = true }
            };
            Engine = GameSession.EngineFactory(content)(WorldState.Restore(change?.Invoke(snapshot) ?? snapshot));
            State = AiState.Create(content) with { Corps = [new(1, 2)], DiplomaticOrder = [2, 1, 3] };
            var context = new CommandContext("player");
            Actions = new(Engine, content, new(content.Military!), new ScenarioRules(content).Governance, 1, context, new(draw ?? (maximum => maximum - 1)), new(), command =>
            {
                Commands.Add(command);
                if (reject) return false;
                var result = Engine.Execute(context, command);
                Assert.True(result.Submission.Accepted, $"{command}: {result.Submission.Rejection}");
                return true;
            });
        }
        internal AiWorkReport Run(AiWork work, int limit = 1) => Actions.Run(work, limit, State, State.Corps[0]);
    }

    public static IEnumerable<object[]> BlockedOriginCases() =>
        from work in Enum.GetValues<AiWork>().Where(StrategyActions.Handles)
        from engaged in new[] { false, true }
        select new object[] { work, engaged };

    [Theory]
    [MemberData(nameof(BlockedOriginCases))]
    public void BlockedMissionOriginsDoNotConsumePairAttempts(AiWork work, bool engaged)
    {
        var basis = Fixture();
        var combat = new CombatProfile(10, 10, 10, 10, 50);
        var content = basis with { Military = basis.Military! with
        {
            Formations = [basis.Military.Formations[0] with { Combat = combat, Attack = new(10, true) }],
            Places = [.. basis.Military.Places.Select(p => p with { Combat = combat })]
        } };
        var h = new Harness(content, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = engaged ? 0 : 5 } : s).ToArray(),
            Units = [.. w.Units.Select(u => u.Id == 20 ? u with { Position = engaged ? new(9, 7) : u.Position } :
                work == AiWork.Confuse ? u with { Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 20 } } : u)],
            Officers = w.Officers.Select(p => work == AiWork.ReturnPrisoner && p.Id == 12
                ? p with { Status = OfficerStatus.Captive, SettlementId = 2 } : p).ToArray(),
            Relations = w.Relations.Select(r => work == AiWork.Gift && r.FirstId == 1 && r.SecondId == 2
                ? r with { Value = 40 } : r).ToArray()
        });
        Assert.Equal(engaged, MilitaryEngagementQuery.Capture(h.Engine.Snapshot, new(content.Military!)).Settlements.Contains(1));
        if (work == AiWork.Surrender) h.State = h.State with { DiplomaticOrder = [1, 2, 3] };
        var before = h.Engine.Snapshot;
        Assert.Equal(0, h.Run(work, 3).Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Theory]
    [InlineData(false, 0, UnitCondition.Normal, 1)]
    [InlineData(false, 9, UnitCondition.Normal, 1)]
    [InlineData(true, 0, UnitCondition.Normal, 0)]
    [InlineData(true, 9, UnitCondition.Normal, 0)]
    [InlineData(true, 0, UnitCondition.Routed, 1)]
    [InlineData(true, 0, UnitCondition.NoFormation, 1)]
    public void ReliefReserveUsesDailyCycleHistoryInsteadOfDepartureWait(bool entered, int wait, UnitCondition condition, int submitted)
    {
        var content = Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 14000 } : s).ToArray() };
        var h = new Harness(content, w => w with { Units = w.Units.Select(u => u.Id == 20 ? u with
            { HasEnteredDailyCycle = entered, DepartureDaysRemaining = wait, Condition = condition, ConditionDaysRemaining = 2 } : u).ToImmutableArray() });
        Assert.Equal(submitted, h.Run(AiWork.Reinforce).Submitted);
    }

    private static ScenarioInitialState UnderAttack(ScenarioInitialState content)
    {
        var combat = new CombatProfile(10, 10, 10, 10, 50);
        return content with
        {
            Military = content.Military! with
            {
                Formations = [content.Military.Formations[0] with { Combat = combat, Attack = new(10, true) }],
                Places = [.. content.Military.Places.Select(p => p with { Combat = combat })]
            },
            Units = [.. content.Units.Select(u => u.Id == 20 ? u with
            {
                Position = new(22, 7), Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 10 }
            } : u)]
        };
    }

    [Theory]
    [InlineData(AiWork.Encourage)]
    [InlineData(AiWork.Reinforce)]
    public void HomeCorpsCanAidAnotherCorpsWithoutBorrowingItsOfficers(AiWork work)
    {
        var h = new Harness(UnderAttack(Fixture()), w => w with
        {
            Corps = [.. w.Corps, new(4, 1, 8, new(100, 100))],
            Simulation = w.Simulation with { NextCorpsId = 5 },
            Units = w.Units.Select(u => u.Id == 10 ? u with { CorpsId = 4 } : u).ToImmutableArray()
        });
        Assert.Equal(1, h.Run(work).Submitted);
        var task = Assert.Single(h.Engine.Snapshot.Simulation.Tasks);
        Assert.Equal(10, task.Journey!.UnitStrategy!.TargetUnitId);
        Assert.Equal(1, task.OriginSettlementId);
        Assert.NotEqual(8, task.OfficerId);
        if (work == AiWork.Reinforce)
        {
            Assert.Equal(3000u, task.Reinforcements!.Soldiers);
            Assert.Equal(497000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        }
    }

    [Theory]
    [InlineData(AiWork.Alienate)]
    [InlineData(AiWork.Burn)]
    [InlineData(AiWork.Seize)]
    [InlineData(AiWork.Gossip)]
    [InlineData(AiWork.RequestAttack)]
    public void MissionsWithoutAPreferenceStillRequireAnEligibleOpponent(AiWork work)
    {
        var h = new Harness(change: w => w with { Relations = [new(1, 2, 60), new(1, 3, 80), new(2, 3, 0)] },
            draw: _ => throw new InvalidOperationException("A protected target must not consume a random draw."));
        Assert.Equal(AiWorkEnd.IneligibleOpponent, h.Run(work).End);
        h.State = h.State with { Corps = [new(1)] };
        Assert.Equal(AiWorkEnd.NoOpponent, h.Run(work).End);
        Assert.Empty(h.Commands);

        var open = new Harness();
        open.State = open.State with { Corps = [new(1)] };
        var report = open.Run(work);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(1, report.Attempts);
        Assert.Null(open.State.Corps[0].Source);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    public void BurnCanPassAnUnreachableOrProtectedPreferenceWithinOneAttempt(int relation)
    {
        var h = new Harness(change: w => w with
        {
            Relations = [new(1, 2, 50), new(1, 3, relation), new(2, 3, 20)]
        });
        h.State = h.State with { Corps = [new(1, 3)] };
        var report = h.Run(AiWork.Burn);
        Assert.Equal(1, report.Attempts);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(2, Assert.IsType<BurnCommand>(Assert.Single(h.Commands)).TargetSettlementId);
    }

    [Fact]
    public void BurnCannotCombineRangeAtOneOpponentWithAdjacencyAtAnother()
    {
        var content = Fixture();
        content = content with
        {
            CityConnections = [new(1, 3), new(3, 1)],
            AiPolicy = content.AiPolicy with { WorkRules = content.AiPolicy.WorkRules.SetItem(AiWork.Burn,
                content.AiPolicy.WorkRules[AiWork.Burn] with { MaximumGeometricDays = 1 }) }
        };
        var h = new Harness(content, w => w with { Relations = [new(1, 2, 0), new(1, 3, 0), new(2, 3, 20)] });
        var report = h.Run(AiWork.Burn, 3);
        Assert.Equal(AiWorkOutcome.EmptyPlan, report.Outcome);
        Assert.Equal(3, report.EmptyPlans);
        Assert.Equal(3, report.Attempts);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecruitmentOfServingTargetsRechecksDiplomaticProtectionAtResolution(bool alliance)
    {
        var content = Fixture();
        var h = new Harness(content, w => w with { Relations = [new(1, 2, 60), new(1, 3, 80), new(2, 3, 0)] });
        var command = new RecruitOfficersCommand(Guid.NewGuid(), 1, 0, [11], 4);
        Assert.True(h.Engine.GetPersonnelJourney(1, 11, 4, PersonnelJourneyKind.Recruit).Available);
        Assert.True(h.Engine.Execute(new("player"), command).Submission.Accepted);
        var state = h.Engine.Snapshot;
        var protectedState = state with { Simulation = state.Simulation with
        {
            Alliance = alliance ? new(3, 1, [1, 2], 10) : null,
            AttackRequests = alliance ? [] : [new(2, 1, 3, 3, 19)]
        } };
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(protectedState));
        Assert.False(engine.GetPersonnelJourney(1, 12, 4, PersonnelJourneyKind.Recruit).Available);
        Assert.Equal(CommandRejection.PersonUnavailable, engine.Execute(new("player"),
            new RecruitOfficersCommand(Guid.NewGuid(), 1, 1, [12], 4)).Submission.Rejection);
        foreach (var seat in engine.Snapshot.Simulation.Controls) engine.EndControl(new(seat.ControllerId));
        var events = engine.AdvanceXun().Events;
        Assert.Contains(events.OfType<TaskCancelledEvent>(), e => e.TaskId == command.CommandId);
        Assert.Empty(events.OfType<RecruitmentResolvedEvent>());
    }

    [Fact]
    public void ThirdPartyCaptureInvalidatesOnlyTheInternalSettlementTargetEvenIfRecaptured()
    {
        var h = new Harness();
        var before = h.Engine.Snapshot;
        var taken = before with
        {
            Settlements = before.Settlements.Select(s => s.Id == 2 ? s with { OwnerId = 3, CorpsId = 3 } : s).ToArray()
        };
        var ai = h.State with { Corps = [new(1, TargetSettlementId: 2), new(3, 2)] };
        Assert.Equal(ai.Corps[0], ai.Reconcile(before, previous: before).Corps[0]);
        var after = ai.Reconcile(taken, previous: before);
        Assert.Equal(new AiCorpsState(1), after.Corps[0]);
        Assert.Equal(ai.Corps[1], after.Corps[1]);
        var source = BattleObjectContext.Capture(before.Units.Single(u => u.Id == 10));
        var capture = new SettlementCapturedEvent(before.Clock, 2, 2, new(10, false), false)
            { Source = source, Attacker = source, Result = taken.Settlements.Single(s => s.Id == 2) };
        Assert.Equal(after.Corps[0], ai.Reconcile(before, previous: before, events: [capture]).Corps[0]);
        var returned = ai.Reconcile(before, previous: before, events:
            [new SettlementTransferredEvent(before.Clock, 2, 2, 3), new SettlementTransferredEvent(before.Clock, 2, 3, 2)]);
        Assert.Equal<AiCorpsState>(after.Corps, returned.Corps);
        var defected = ai.Reconcile(before, previous: before, events:
            [new PersonnelTerritoryTransferredEvent(before.Clock, 2, 2, 3, 20),
             new PersonnelTerritoryTransferredEvent(before.Clock, 2, 3, 2, 21)]);
        Assert.Equal<AiCorpsState>(after.Corps, defected.Corps);
        Assert.Equal<AiCorpsState>(ai.Corps, ai.Reconcile(before, previous: before, events:
            [new SettlementTransferredEvent(before.Clock, 3, 2, 3)]).Corps);
    }

    [Fact]
    public void LowMoraleOnTheMarchAloneDoesNotInviteEncouragement()
    {
        var h = new Harness();
        Assert.Equal(0, h.Run(AiWork.Encourage).Attempts);
        Assert.Empty(h.Commands);
    }

    public static IEnumerable<object[]> DailyCycleCases() =>
        from work in new[] { AiWork.FalseReport, AiWork.Confuse, AiWork.Encourage, AiWork.Reinforce }
        from advanced in new[] { false, true }
        from entered in new[] { false, true }
        from commanded in new[] { false, true }
        select new object[] { work, advanced, entered, commanded };

    [Theory]
    [MemberData(nameof(DailyCycleCases))]
    public void UnitActionsUseDailyCycleHistoryWithoutDeploymentDifficultyException(AiWork work, bool advanced, bool entered, bool commanded)
    {
        var content = work == AiWork.Encourage ? UnderAttack(Fixture()) : Fixture();
        content = content with { AiPolicy = content.AiPolicy with { Advanced = advanced } };
        var h = new Harness(content, w => w with { Units = w.Units.Select(u => u with
        {
            HasEnteredDailyCycle = entered, CommandedThisXun = commanded,
            Order = work == AiWork.Confuse && u.Id == 10
                ? new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 20 } : u.Order
        }).ToImmutableArray() });
        Assert.Equal(entered ? 1 : 0, h.Run(work).Submitted);
    }

    [Fact]
    public void AutomaticGossipTreatsBothDirectionsAsOnePairButManualFollowUpIsAllowed()
    {
        var basis = Fixture();
        var content = basis with { Officers = [.. basis.Officers, Person(30, 3, 3, 60)] };
        var h = new Harness(content, w => w with { Relations = [new(1, 2, 0), new(1, 3, 0), new(2, 3, 20)] });
        var report = h.Run(AiWork.Gossip, 3);
        Assert.Equal(1, report.Attempts);
        Assert.Equal(1, report.Submitted);
        var first = Assert.IsType<GossipCommand>(Assert.Single(h.Commands));
        h.State = h.State with { Corps = [new(1, first.SecondTargetForceId)] };
        Assert.Equal(AiWorkEnd.NoCandidates, h.Run(AiWork.Gossip).End);

        var snapshot = h.Engine.Snapshot;
        int actor = snapshot.Officers.First(p => p.OwnerId == 1 && p.SettlementId == 1 && !p.Acted).Id;
        Assert.True(h.Engine.Execute(new("player"), new GossipCommand(Guid.NewGuid(), 1,
            snapshot.Simulation.NextSequence, actor, first.SecondTargetForceId, first.FirstTargetForceId)).Submission.Accepted);
    }

    [Theory]
    [InlineData(AiWork.FalseReport, "unit-strategy")]
    [InlineData(AiWork.Confuse, "unit-strategy")]
    [InlineData(AiWork.Encourage, "unit-strategy")]
    [InlineData(AiWork.Reinforce, "unit-strategy")]
    [InlineData(AiWork.Alienate, "strategy-alienate")]
    [InlineData(AiWork.Burn, "strategy-burn")]
    [InlineData(AiWork.Seize, "strategy-seize")]
    [InlineData(AiWork.Gossip, "strategy-gossip")]
    [InlineData(AiWork.RequestAttack, "diplomacy-attack-request")]
    [InlineData(AiWork.Surrender, "diplomacy-surrender")]
    public void ProductionWorkStartsRealPublicMission(AiWork work, string kind)
    {
        var h = new Harness(work == AiWork.Encourage ? UnderAttack(Fixture()) : null,
            change: w => work == AiWork.Confuse ? w with { Units = w.Units.Select(u => u.Id == 10
            ? u with { Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 20 } } : u).ToImmutableList() } : w);
        if (work == AiWork.Surrender) h.State = h.State with { DiplomaticOrder = [1, 2, 3] };
        Assert.Equal(1, h.Run(work).Submitted);
        var task = Assert.Single(h.Engine.Snapshot.Simulation.Tasks);
        Assert.Equal(kind, task.Kind);
        Assert.True(h.Engine.Snapshot.Officers.Single(p => p.Id == task.OfficerId).Acted);
        if (work == AiWork.Reinforce)
        {
            Assert.Equal(497000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
            Assert.Equal(3000u, task.Reinforcements!.Soldiers);
        }
    }

    [Theory]
    [InlineData(AiWork.Burn)]
    [InlineData(AiWork.Seize)]
    public void BuildingStrategiesUseTheAppointedCommanderAfterTheRulerLeaves(AiWork work)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(p => p.State.Id == 2
            ? p with { State = p.State with { BaseAbilities = new(100, 100, 100, 100) } } : p).ToArray() };
        var h = new Harness(content, change: w =>
        {
            int active = w.Simulation.ActiveControl;
            int enemy = w.Simulation.Controls.IndexOf(w.Simulation.Controls.Single(c => c.ForceId == 2));
            var engine = GameSession.EngineFactory(content)(WorldState.Restore(w with
                { Simulation = w.Simulation with { ActiveControl = enemy } }));
            Assert.True(engine.Execute(new(w.Simulation.Controls[enemy].ControllerId),
                new SearchCommand(Guid.NewGuid(), 2, engine.Snapshot.Simulation.NextSequence, [2], 2)).Submission.Accepted);
            var after = engine.Snapshot;
            Assert.False(after.Officers.Single(p => p.Id == 2).IsCommander);
            Assert.True(after.Officers.Single(p => p.Id == 4).IsCommander);
            return after with { Simulation = after.Simulation with { ActiveControl = active } };
        });
        Assert.Equal(1, h.Run(work).Submitted);
    }

    [Theory]
    [InlineData(GiftKind.Money, 10000u)]
    [InlineData(GiftKind.Food, 100000u)]
    public void GiftForecastAndSubmissionUseSamePayloadAndRejectedTargetDoesNotSpendResources(GiftKind kind, uint amount)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 1000 } : s).ToArray(),
            Information = content.Information with
            {
                Corps = content.Information.Corps.Select(c => c.Id == 1 ? c with
                    { Treasury = kind == GiftKind.Money ? new(100000, 0) : new(0, 1000000) } : c).ToArray(),
                Relations = [new(1, 2, 40), new(1, 3, 80), new(2, 3, 20)]
            }
        };
        var h = new Harness(content);
        var before = h.Engine.Snapshot;
        Assert.Equal(1, h.Run(AiWork.Gift).Submitted);
        var command = Assert.IsType<GiftCommand>(Assert.Single(h.Commands));
        Assert.Equal(2, command.TargetForceId);
        Assert.Equal(new(kind, amount, null), command.Offer);
        Assert.Equal(kind == GiftKind.Money ? DiplomacyMath.GiftMoneyThreshold(100, 40, amount) :
                DiplomacyMath.GiftFoodThreshold(100, 40, amount),
            GameSession.EngineFactory(content)(WorldState.Restore(before)).GetMissionDecision(new("player"), command).Threshold);
        var treasury = h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury;
        Assert.Equal(kind == GiftKind.Money ? 90000u : 900000u, kind == GiftKind.Money ? treasury.Money : treasury.Food);
        var rejected = new Harness(content, reject: true);
        var original = rejected.Engine.Snapshot;
        Assert.Equal(1, rejected.Run(AiWork.Gift).Rejected);
        StateAssert.Equal(original, rejected.Engine.Snapshot);
    }

    [Fact]
    public void GiftStoppedByReservesCountsTheConsumedAttemptAsAnEmptyPlan()
    {
        var h = new Harness(Fixture(), change: w => w with
        {
            Relations = [new(1, 2, 40), new(1, 3, 80), new(2, 3, 20)],
            Corps = [.. w.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(0, 0) } : c)]
        });
        var report = h.Run(AiWork.Gift);
        Assert.Equal(AiWorkEnd.ReserveReached, report.End);
        Assert.Equal(AiWorkOutcome.EmptyPlan, report.Outcome);
        Assert.Equal(1, report.Attempts);
        Assert.Equal(1, report.EmptyPlans);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void GiftAcceptsScoresAboveOneHundredAndKeepsTargetOuterOrder()
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(p => p.State.Id == 1 ? p with { State = p.State with { BaseAbilities = new(115, 115, 115, 115) } } : p).ToArray() };
        var h = new Harness(content, change: w => w with { Relations = [new(1, 2, 100), new(1, 3, 100), new(2, 3, 0)],
            Simulation = w.Simulation with { Alliance = new(3, 2, [1, 2], 10) } });
        Assert.Equal(1, h.Run(AiWork.Gift).Submitted);
        Assert.Equal(2, Assert.IsType<GiftCommand>(Assert.Single(h.Commands)).TargetForceId);
    }

    [Fact]
    public void BarbarianCannotInitiateAutomaticGifts()
    {
        var h = new Harness(change: w => w with
        {
            Forces = w.Forces.Select(f => f.Id == 1 ? f with { IsBarbarian = true } : f).ToArray(),
            Relations = [new(1, 2, 40), new(1, 3, 80), new(2, 3, 20)]
        });
        var before = h.Engine.Snapshot;
        Assert.Equal(0, h.Run(AiWork.Gift).Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void AutomaticGiftDoesNotTargetBarbarians()
    {
        var h = new Harness(change: w => w with
        {
            Forces = w.Forces.Select(f => f.Id == 2 ? f with { IsBarbarian = true } : f).ToArray(),
            Relations = [new(1, 2, 40), new(1, 3, 80), new(2, 3, 20)]
        });
        Assert.Equal(0, h.Run(AiWork.Gift).Attempts);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(4999u, 0u, 0L, 0L, null, 0u)]
    [InlineData(5000u, 0u, 0L, 0L, GiftKind.Money, 1000u)]
    [InlineData(49999u, 0u, 0L, 0L, GiftKind.Money, 9999u)]
    [InlineData(50000u, 0u, 0L, 0L, GiftKind.Money, 10000u)]
    [InlineData(100000u, 0u, 0L, 0L, GiftKind.Money, 10000u)]
    [InlineData(26000u, 0u, 18000L, 0L, GiftKind.Money, 3000u)]
    [InlineData(0u, 49999u, 0L, 0L, null, 0u)]
    [InlineData(0u, 50000u, 0L, 0L, GiftKind.Food, 10000u)]
    [InlineData(4999u, 50000u, 0L, 0L, GiftKind.Food, 10000u)]
    [InlineData(5000u, 50000u, 0L, 0L, GiftKind.Money, 1000u)]
    [InlineData(0u, 60003u, 0L, 20003L, null, 0u)]
    [InlineData(0u, 60004u, 0L, 20003L, GiftKind.Food, 10000u)]
    [InlineData(0u, 100000u, 0L, 0L, GiftKind.Food, 20000u)]
    [InlineData(0u, 499999u, 0L, 0L, GiftKind.Food, 99999u)]
    [InlineData(0u, 500000u, 0L, 0L, GiftKind.Food, 100000u)]
    [InlineData(0u, 1000000u, 0L, 0L, GiftKind.Food, 100000u)]
    [InlineData(0u, 100000u, 0L, 40000L, GiftKind.Food, 15000u)]
    [InlineData(5000u, 50049u, 0L, 0L, GiftKind.Money, 1000u)]
    [InlineData(5000u, 50050u, 0L, 0L, GiftKind.Food, 10010u)]
    [InlineData(50000u, 500000u, 0L, 0L, GiftKind.Money, 10000u)]
    public void AutomaticGiftPreservesReservesAndChoosesOneAffordableResource(uint money, uint food,
        long salary, long rations, GiftKind? kind, uint amount)
    {
        var input = new DomesticInputs(1, money, food, salary, rations, false, [],
            ImmutableDictionary<int, OfficerAbilities>.Empty);
        var offer = StrategyActions.Gift(input);
        if (kind is null) Assert.Null(offer);
        else Assert.Equal(new GiftOffer(kind.Value, amount, null), offer);
    }

    [Fact]
    public void GiftDoesNotReachAForceBehindAnotherRealm()
    {
        var h = new Harness(change: w => w with { Relations = [new(1, 2, 80), new(1, 3, 40), new(2, 3, 20)] });
        h.State = h.State with { DiplomaticOrder = [3, 1, 2] };
        var before = h.Engine.Snapshot;
        Assert.Equal(0, h.Run(AiWork.Gift).Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void DiplomaticRankAndAnAutonomousPreferenceAloneDoNotJustifyMissions()
    {
        var h = new Harness(change: w => w with
        {
            Units = w.Units.Select(u => u with { Order = null }).ToArray(),
            Relations = [new(1, 2, 35), new(1, 3, 80), new(2, 3, 20)]
        });
        Assert.Equal(0, h.Run(AiWork.Gift).Attempts);
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void AThreatenedForceMaySeekPeaceWithALowerRankedAttackerOnlyOnce()
    {
        var h = new Harness(change: w => w with { Relations = [new(1, 2, 35), new(1, 3, 80), new(2, 3, 20)] });
        h.State = h.State with { DiplomaticOrder = [1, 2, 3] };
        Assert.Equal(1, h.Run(AiWork.Gift).Submitted);
        Assert.Equal(0, h.Run(AiWork.Gift).Attempts);
        Assert.Equal(0, h.Run(AiWork.Surrender).Attempts);
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.IsType<GiftCommand>(Assert.Single(h.Commands));
    }

    [Fact]
    public void RequestRespectsOtherSendersVisitsAndOutstandingMissions()
    {
        var h = new Harness();
        var now = h.Engine.Snapshot.Clock;
        var visit = new DiplomaticVisit(AiWork.RequestAttack, 2, 3, now);
        h.State = h.State with { RecentDiplomacy = [visit] };
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.False(h.State.CanVisit(AiWork.RequestAttack, 1, 3, now.Advance().Advance()));
        var month = now.Advance().Advance().Advance();
        Assert.True(h.State.CanVisit(AiWork.RequestAttack, 1, 3, month));
        Assert.False(h.State.CanVisit(AiWork.RequestAttack, 2, 3, month));
        Assert.True(h.State.CanVisit(AiWork.RequestAttack, 2, 3, month.Advance().Advance().Advance()));
        h.State = h.State with { RecentDiplomacy = [] };
        Assert.Equal(1, h.Run(AiWork.RequestAttack).Submitted);
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.Single(h.Commands);
    }

    [Fact]
    public void RequestSkipsAnInviteeUnableToFightEvenWhenItCouldDemandPayment()
    {
        var h = new Harness(change: w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 9999 } : s).ToArray(),
            Simulation = w.Simulation with { Controls = [.. w.Simulation.Controls.Select(c => c.ForceId == 3
                ? c with { Kind = ControllerKind.Player } : c)] },
            Forces = w.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 11 } : f).ToArray(),
            Officers = w.Officers.Select(p => p.Id == 11 ? p with { Status = OfficerStatus.Strategist } : p).ToArray()
        });
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.True(h.Engine.Execute(new("player"), new RequestAttackCommand(Guid.NewGuid(), 1,
            h.Engine.NextCommandSequence, 11, 3, 2)).Submission.Accepted);
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(59, true)]
    [InlineData(60, false)]
    [InlineData(100, false)]
    public void AllianceLeaderDoesNotKeepSendingGiftsToFriendlyMembers(int relation, bool expected)
    {
        var h = new Harness(change: w => w with
        {
            Relations = [new(1, 2, relation), new(1, 3, 80), new(2, 3, 20)],
            Simulation = w.Simulation with { Alliance = new(3, 1, [1, 2], 10) }
        });
        Assert.Equal(expected ? 1 : 0, h.Run(AiWork.Gift).Submitted);
        Assert.Equal(expected ? 1 : 0, h.Commands.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllianceTargetCannotInitiateGiftsEvenToOtherwiseEligibleNeighbors(bool sourceIsTarget)
    {
        var h = new Harness(change: w => w with
        {
            Relations = [new(1, 2, 40), new(1, 3, 80), new(2, 3, 20)],
            Simulation = w.Simulation with { Alliance = sourceIsTarget ? new(1, 2, [2, 3], 10) : new(2, 1, [1, 3], 10) }
        });
        var before = h.Engine.Snapshot;
        Assert.Equal(0, h.Run(AiWork.Gift).Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturnPrisonerUsesSpecializedPoliticsAndRealRecoveryTask(bool playerHolder)
    {
        var content = Fixture();
        content = content with { Officers = [.. content.Officers, Person(30, 1, 2, 90, OfficerStatus.Captive)] };
        int draws = 0;
        var h = new Harness(content, change: w => w with { Simulation = w.Simulation with
            { Controls = w.Simulation.Controls.Select(c => c.ForceId == 2 && playerHolder
                ? c with { Kind = ControllerKind.Player } : c).ToImmutableArray() } },
            draw: maximum => { draws++; return maximum - 1; });
        Assert.Equal(1, h.Run(AiWork.ReturnPrisoner).Submitted);
        Assert.Equal(0, draws); // No adviser uses actual public feasibility, not the unknown-opinion draw.
        Assert.Equal(30, Assert.IsType<ReturnPrisonerCommand>(Assert.Single(h.Commands)).PrisonerId);
    }

    [Fact]
    public void EqualPrisonerScoresPreserveHoldingForceOrderBeforeOfficerOrder()
    {
        var content = Fixture();
        var h = new Harness(content with { Officers = [.. content.Officers,
            Person(30, 1, 3, 90, OfficerStatus.Captive), Person(31, 1, 2, 90, OfficerStatus.Captive)] });
        Assert.Equal(1, h.Run(AiWork.ReturnPrisoner).Submitted);
        Assert.Equal(31, Assert.IsType<ReturnPrisonerCommand>(Assert.Single(h.Commands)).PrisonerId);
        Assert.Equal(1, h.Run(AiWork.ReturnPrisoner).Submitted);
        Assert.Equal(30, Assert.IsType<ReturnPrisonerCommand>(h.Commands[1]).PrisonerId);
        Assert.Equal(0, h.Run(AiWork.ReturnPrisoner).Attempts);
        Assert.Equal(2, h.Commands.Count);
    }

    [Fact]
    public void NoAdviserDoesNotTurnAnImpossibleMissionIntoCertainSuccess()
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(p => p.State.OwnerId == 1 && p.State.UnitId is null
            ? p with { State = p.State with { BaseAbilities = new(45, 45, 45, 45) } } : p).ToArray() };
        var h = new Harness(content, change: w => w with { Units = w.Units.Select(u => u.Id == 20 ? u with { Morale = 100 } : u).ToImmutableList(),
            Officers = w.Officers.Select(p => p.Id == 9 ? p with { BaseAbilities = new(115, 115, 115, 115) } : p).ToImmutableList() });
        var report = h.Run(AiWork.FalseReport, 3);
        Assert.Equal(3, report.Attempts);
        Assert.Equal(3, report.EmptyPlans);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(12999u, false, true)]
    [InlineData(12999u, false, false)]
    [InlineData(13000u, false, true)]
    [InlineData(13000u, false, false)]
    [InlineData(14999u, false, true)]
    [InlineData(14999u, false, false)]
    [InlineData(15000u, true, true)]
    [InlineData(15000u, true, false)]
    public void ReliefCountsIncomingAttackBeforeKeepingGarrison(uint soldiers, bool succeeds, bool visible)
    {
        var h = new Harness(change: w => w with { Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = soldiers } : s).ToImmutableList(),
            Simulation = w.Simulation with { OtherForceOrdersVisible = visible } });
        Assert.Equal(succeeds ? 1 : 0, h.Run(AiWork.Reinforce).Submitted);
    }

    [Theory]
    [InlineData(false, false, 13000u, 1)]
    [InlineData(true, false, 13000u, 1)]
    [InlineData(true, true, 13000u, 0)]
    [InlineData(true, true, 15000u, 1)]
    public void ReliefExcludesUnreachablePressureWithoutRejectingTheSource(bool unreachable, bool nearby, uint soldiers, int submitted)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = soldiers } : s).ToArray(),
            Military = content.Military! with
            {
                Terrains = [new(0, 1, null), new(1, null, null)],
                TerrainIds = Enumerable.Range(0, 60).Select(i => unreachable && i % 20 == 10 ? 1 : 0).ToImmutableArray()
            }
        };
        var h = new Harness(content, w =>
        {
            var world = w with { Units = w.Units.Select(u => u.Id == 20 ? u with { Position = new(87, 7) } : u).ToImmutableArray() };
            return nearby ? world with
            {
                Units = [.. world.Units, w.Units.Single(u => u.Id == 20) with { Id = 21, CommanderId = 19,
                    MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(19, BattleRank.Middle)) }],
                Officers = [.. world.Officers, w.Officers.Single(p => p.Id == 9) with { Id = 19, UnitId = 21 }],
                Simulation = world.Simulation with { NextUnitId = 22 }
            } : world;
        });
        Assert.Equal(submitted, h.Run(AiWork.Reinforce).Submitted);
        if (submitted == 0) Assert.Empty(h.Commands);
        else
        {
            var command = Assert.IsType<UnitStrategyCommand>(Assert.Single(h.Commands));
            Assert.Equal(10, command.TargetUnitId);
            Assert.Equal(soldiers - 3000, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReliefConsumesFailedTargetAndRetriesRemainingTargetWithinSameAttempt(bool secondTarget)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = [content.Settlements[0] with { Soldiers = 14000 }, .. content.Settlements.Skip(1),
                content.Settlements[0] with { Id = 4, X = 0, NameKey = "relief-source" }],
            Officers = content.Officers.Select(p => p.State.Id == 12
                ? p with { State = p.State with { SettlementId = 4 } } : p).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3, [4] = 1 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three", [4] = "relief-source" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(4, new(2, 7), new(1, 1))) }
        };
        var h = new Harness(content, change: w => secondTarget ? w with
        {
            Units = [.. w.Units, w.Units.Single(u => u.Id == 10) with { Id = 11, Soldiers = 6000,
                Position = new(22, 7), CommanderId = 18, MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(18, BattleRank.Middle)) }],
            Officers = [.. w.Officers, w.Officers.Single(p => p.Id == 8) with { Id = 18, UnitId = 11 }]
        } : w);
        var report = h.Run(AiWork.Reinforce);
        Assert.Equal(1, report.Attempts);
        Assert.Equal(secondTarget ? 1 : 0, report.Submitted);
        if (secondTarget)
        {
            var command = Assert.IsType<UnitStrategyCommand>(Assert.Single(h.Commands));
            Assert.Equal(11, command.TargetUnitId);
            Assert.Equal(12, command.OfficerId);
        }
        else Assert.Empty(h.Commands);
        Assert.Equal(14000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(AiWork.FalseReport)]
    [InlineData(AiWork.Confuse)]
    public void HostileStrategyDecisionsIgnorePlayerOrderDisplay(AiWork work)
    {
        var visibleDraws = new List<int>();
        var hiddenDraws = new List<int>();
        Harness Create(bool visible, List<int> draws) => new(change: w => w with
        {
            Simulation = w.Simulation with { OtherForceOrdersVisible = visible },
            Units = w.Units.Select(u => u.Id == 10 && work == AiWork.Confuse ? u with
                { Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 20 } } : u).ToImmutableArray()
        }, draw: maximum => { draws.Add(maximum); return maximum - 1; });
        var visible = Create(true, visibleDraws);
        var hidden = Create(false, hiddenDraws);
        Assert.Equal(1, visible.Run(work).Submitted);
        Assert.Equal(1, hidden.Run(work).Submitted);
        Assert.Equal(visibleDraws, hiddenDraws);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(visible.Commands),
            System.Text.Json.JsonSerializer.Serialize(hidden.Commands));
        var world = hidden.Engine.Snapshot;
        StateAssert.Equal(visible.Engine.Snapshot, world with
            { Simulation = world.Simulation with { OtherForceOrdersVisible = true } });
    }

    [Fact]
    public void ReliefDecisionsAndRandomConsumptionIgnorePlayerOrderDisplay()
    {
        var visibleDraws = new List<int>();
        var hiddenDraws = new List<int>();
        Harness Create(bool visible, List<int> draws) => new(change: w => w with
        { Simulation = w.Simulation with { OtherForceOrdersVisible = visible } },
            draw: maximum => { draws.Add(maximum); return maximum - 1; });
        var visible = Create(true, visibleDraws);
        var hidden = Create(false, hiddenDraws);
        Assert.Equal(1, visible.Run(AiWork.Reinforce).Submitted);
        Assert.Equal(1, hidden.Run(AiWork.Reinforce).Submitted);
        Assert.Equal(visibleDraws, hiddenDraws);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(visible.Commands),
            System.Text.Json.JsonSerializer.Serialize(hidden.Commands));
        var world = hidden.Engine.Snapshot;
        StateAssert.Equal(visible.Engine.Snapshot, world with
            { Simulation = world.Simulation with { OtherForceOrdersVisible = true } });
    }

    [Fact]
    public void SelectedPairIsConsumedOnRejectionWithoutMutatingPublicState()
    {
        var content = Fixture();
        content = content with { Officers = [.. content.Officers, Person(30, 3, 3, 60), Person(31, 3, 3, 60)] };
        int draws = 0;
        var h = new Harness(content, w => w with { Relations = [new(1, 2, 50), new(1, 3, 0), new(2, 3, 20)] },
            draw: bound => { draws++; return bound - 1; }, reject: true);
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.Alienate, 5);
        Assert.Equal(2, report.Rejected); // Two non-ruler targets, each consumed even after refusal.
        Assert.Equal(1, draws);
        Assert.All(h.Commands, command => Assert.Contains(Assert.IsType<AlienateCommand>(command).TargetOfficerId, new[] { 4, 9 }));
        Assert.Equal(2, h.Commands.Count);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    // Keep the first Inspire decision on its numeric threshold, independent of adviser predictions.
    private static ScenarioInitialState InspireWithoutAdviser(ScenarioInitialState basis) => UnderAttack(basis with
    {
        Officers = basis.Officers.Select(o => o.State.Id is 11 or 12
            ? o with { State = o.State.WithLoyalty(1, 70) } : o).ToArray()
    });

    [Fact]
    public void DelegatedProductionStrategySurvivesSaveWithoutRepeatingWork()
    {
        var content = InspireWithoutAdviser(Fixture());
        content = content with
        {
            Information = content.Information with { Corps = content.Information.Corps.ToArray() },
            AiPolicy = content.AiPolicy with
            {
                WorkRules = content.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Value with
                    { OpeningWaitDays = p.Key == AiWork.Encourage ? 0 : 10000 }),
            }
        };
        var session = GameSession.Start(content, 42, companionSettings: new() { PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        var request = session.Request(new EndControlOperation());
        var result = session.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Contains(result.Events.OfType<TaskStartedEvent>(), e => e.Task.Journey?.UnitStrategy?.Strategy == UnitStrategyKind.Inspire);
        var after = session.Capture();
        Assert.Equal(SessionDisposition.AlreadyProcessed, session.Apply(request).Disposition);
        StateAssert.Equal(after, session.Capture());
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        restored.ConfigureCompanion(session.Companion);
        for (int i = 0; i < 4; i++)
        {
            EventAssert.Equal(session.AdvanceXun().Events, restored.AdvanceXun().Events);
            StateAssert.Equal(session.Capture(), restored.Capture());
        }
    }

    [Theory]
    [InlineData(AiWork.FalseReport, true, false, 20, 1)]
    [InlineData(AiWork.FalseReport, false, true, 20, 0)]
    [InlineData(AiWork.Confuse, true, false, 20, 0)]
    [InlineData(AiWork.Confuse, false, true, 20, 0)]
    [InlineData(AiWork.Confuse, false, false, 20, 1)]
    public void HostileStrategyUsesWorkSpecificFriendlyUnitScope(AiWork work, bool personnel,
        bool embedded, int target, int submitted)
    {
        var h = new Harness(change: w => w with { Units = w.Units.Select(u => u.Id == 10 ? u with
            { IsPersonnel = personnel, IsEmbedded = embedded,
                Order = new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = target } } : u).ToImmutableList() });
        Assert.Equal(submitted, h.Run(work).Submitted);
    }

    [Fact]
    public void ErroneousFavorableAdviceCannotAuthorizeImpossibleSurrender()
    {
        var h = new Harness(change: w => w with
        {
            Simulation = w.Simulation with { InitialSeed = Enumerable.Range(1, 100).Select(i => (ulong)i)
                .First(seed => ConditionalRandom.Percentile(seed, ConditionalRandomPurpose.Surrender, w.Clock, 1, 2) >= 60) },
            Forces = w.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 11 } : f).ToArray(),
            Officers = w.Officers.Select(p => p.Id switch
            {
                11 => p with { Status = OfficerStatus.Strategist, BaseAbilities = new(60, 60, 60, 60) },
                2 => p with { AutomaticSurrenderAllowed = false },
                _ => p
            }).ToArray()
        });
        h.State = h.State with { DiplomaticOrder = [1, 2, 3] };
        Assert.Equal(AdviserOpinion.Favorable, h.Engine.GetSurrenderAdvice(1, 1, 2).Opinion);
        Assert.Equal(0, h.Run(AiWork.Surrender).Submitted);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void SurrenderDoesNotConsumeAttemptsForANonAdjacentRealm()
    {
        var h = new Harness(change: w => w with { Relations = [new(1, 2, 80), new(1, 3, 0), new(2, 3, 20)] });
        h.State = h.State with { DiplomaticOrder = [1, 2, 3] };
        Assert.Equal(0, h.Run(AiWork.Surrender).Attempts);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void ReturnPrisonerCanRecoverPeopleHeldByBarbariansWithoutAdjacency()
    {
        var content = Fixture();
        content = content with { Officers = [.. content.Officers, Person(30, 1, 3, 90, OfficerStatus.Captive)] };
        var h = new Harness(content, change: w => w with
            { Forces = w.Forces.Select(f => f.Id == 3 ? f with { IsBarbarian = true } : f).ToArray() });
        Assert.Equal(1, h.Run(AiWork.ReturnPrisoner).Submitted);
        var command = Assert.IsType<ReturnPrisonerCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.TargetForceId);
        Assert.Equal(30, command.PrisonerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttackRequestRangeFollowsTheRequestedRulerInsteadOfAnyOwnedCity(bool rulerNearby)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = [.. content.Settlements, content.Settlements[2] with { Id = 4, X = 3, NameKey = "near" }],
            Officers = content.Officers.Select(p => p.State.Id == 3 && rulerNearby
                ? p with { State = p.State with { SettlementId = 4 } } : p).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3, [4] = 1 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three", [4] = "near" },
            Military = content.Military! with { Places = content.Military.Places.Add(new(4, new(17, 7), new(1, 1))) },
            AiPolicy = content.AiPolicy with { WorkRules = content.AiPolicy.WorkRules.SetItem(AiWork.RequestAttack,
                content.AiPolicy.WorkRules[AiWork.RequestAttack] with { MaximumGeometricDays = 1 }) }
        };
        var h = new Harness(content);
        Assert.Equal(rulerNearby ? 1 : 0, h.Run(AiWork.RequestAttack).Submitted);
        Assert.Equal(rulerNearby ? 1 : 0, h.Commands.Count);
    }

    [Fact]
    public void AutomaticRequestsSkipBarbarianInviteesButPlayersCanStillInviteThem()
    {
        var h = new Harness(change: w => w with
            { Forces = w.Forces.Select(f => f.Id == 3 ? f with { IsBarbarian = true } : f).ToArray() });
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.Empty(h.Commands);
        var request = new RequestAttackCommand(Guid.NewGuid(), 1, h.Engine.NextCommandSequence, 11, 3, 2);
        Assert.Equal(CommandRejection.None, h.Engine.GetPreparationEligibility(new("player"), request));
        Assert.True(h.Engine.Execute(new("player"), request).Submission.Accepted);
    }

    [Fact]
    public void AttackRequestComparesBuildingThresholdsWithinThePreferredRequestedForce()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = [.. content.Settlements.Select(s => s.Id == 2 ? s with { X = 9 } : s),
                content.Settlements[0] with { Id = 4, X = 6, NameKey = "near-envoy" },
                content.Settlements[1] with { Id = 5, X = 2, NameKey = "other-target" }],
            Officers = content.Officers.Select(p => p.State.Id == 12
                ? p with { State = p.State with { SettlementId = 4 } } : p).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3, [4] = 1, [5] = 5 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three", [4] = "near-envoy", [5] = "other-target" },
            CityConnections = [.. content.CityConnections, new(5, 3), new(3, 5)],
            Military = content.Military! with
            {
                Places = content.Military.Places.SetItem(1, new(2, new(47, 7), new(1, 1)))
                    .Add(new(4, new(32, 7), new(1, 1))).Add(new(5, new(12, 7), new(1, 1))),
                RegionIds = content.Military.RegionIds.SetItem(22, 2)
            },
            Information = content.Information with { Relations = [new(1, 2, 0), new(1, 3, 100), new(2, 3, 20)] }
        };
        var h = new Harness(content);
        var first = h.Engine.GetMissionDecision(new("player"), new RequestAttackCommand(Guid.NewGuid(), 1, 0, 12, 3, 2));
        var second = h.Engine.GetMissionDecision(new("player"), new RequestAttackCommand(Guid.NewGuid(), 1, 0, 1, 3, 5));
        Assert.True(second.Threshold > first.Threshold);
        Assert.Equal(1, h.Run(AiWork.RequestAttack).Submitted);
        var command = Assert.IsType<RequestAttackCommand>(Assert.Single(h.Commands));
        Assert.Equal(5, command.TargetSettlementId);
        Assert.Equal(1, command.OfficerId);
    }

    [Fact]
    public void AttackRequestExcludesFacilitiesWithoutAnAuthoredDiplomacyRole()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 2 ? s with
                { Kind = SettlementKind.Facility } : s).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 3, [3] = 3 },
            CityConnections = [new(1, 3), new(3, 1)],
            Military = content.Military! with
            {
                Facilities = [new(9000, 0, 500, new(1, 1), 0, false, true, true, 500000, null, null, null, []) { IsHarbor = true }],
                Places = content.Military.Places.Select(p => p with { FacilityTypeId = 9000 }).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void AttackRequestRequiresTheAttackTargetToBeTheSourcesStrategicOpponent()
    {
        var h = new Harness(change: w => w with { Relations = [new(1, 2, 60), new(1, 3, 100), new(2, 3, 20)] });
        Assert.Equal(0, h.Run(AiWork.RequestAttack).Attempts);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void AttackRequestCanCoordinateOnTheRequestedForcesFrontAwayFromTheSource()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = [.. content.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 9999 } : s),
                content.Settlements[1] with { Id = 5, X = 21, NameKey = "far-front" }],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3, [5] = 5 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three", [5] = "far-front" },
            CityConnections = [.. content.CityConnections, new(3, 5), new(5, 3)],
            Military = content.Military! with
            {
                Width = 26,
                TerrainIds = Enumerable.Repeat(0, 78).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 78).Select(i => (int?)(i % 26 < 6 ? 1 : i % 26 < 12 ? 2 : i % 26 < 18 ? 3 : 5)).ToImmutableArray(),
                Places = content.Military.Places.Add(new(5, new(107, 7), new(1, 1)))
            },
            Information = content.Information with { Relations = [new(1, 2, 0), new(1, 3, 100), new(2, 3, 20)] }
        };
        var h = new Harness(content);
        var geography = new StrategicGeography(content, new(content.Military!), h.Engine.Snapshot);
        Assert.DoesNotContain(geography.Neighbors(5), p => p.OwnerId == 1);
        Assert.Contains(geography.Neighbors(5), p => p.OwnerId == 3);
        Assert.Equal(1, h.Run(AiWork.RequestAttack).Submitted);
        Assert.Equal(5, Assert.IsType<RequestAttackCommand>(Assert.Single(h.Commands)).TargetSettlementId);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void AttackRequestToPlayerDistinguishesMissingAdviserFromUnpredictableOpinion(bool hasAdviser, int submitted)
    {
        var h = new Harness(change: w => w with
        {
            Relations = [new(1, 2, 0), new(1, 3, 60), new(2, 3, 20)],
            Forces = w.Forces.Select(f => f.Id == 1 ? f with { AdviserId = hasAdviser ? 11 : null } : f).ToArray(),
            Officers = w.Officers.Select(p => p.Id == 11 && hasAdviser ? p with { Status = OfficerStatus.Strategist } : p).ToArray(),
            Simulation = w.Simulation with { Controls = w.Simulation.Controls.Select(c => c.ForceId == 3
                ? c with { Kind = ControllerKind.Player } : c).ToImmutableArray() }
        });
        Assert.Equal(submitted, h.Run(AiWork.RequestAttack).Submitted);
    }

    [Fact]
    public void AttackRequestToPlayerDoesNotUseFreeAcceptanceThresholdAsCandidateGate()
    {
        var content = Fixture();
        content = content with { Information = content.Information with
            { Relations = [new(1, 2, 0), new(1, 3, 60), new(2, 3, 20)] } };
        var h = new Harness(content, w => w with
        {
            Forces = w.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 11 } : f).ToArray(),
            Officers = w.Officers.Select(p => p.Id == 11 ? p with { Status = OfficerStatus.Strategist } : p).ToArray(),
            Simulation = w.Simulation with
                { Controls = w.Simulation.Controls.Select(c => c.ForceId == 3 ? c with { Kind = ControllerKind.Player } : c).ToImmutableArray() }
        });
        var preview = h.Engine.GetMissionDecision(new("player"), new RequestAttackCommand(Guid.NewGuid(), 1, 0, 11, 3, 2));
        Assert.Equal(CommandRejection.None, preview.Advice.Rejection);
        Assert.Equal(AdviserOpinion.Unavailable, preview.Advice.Opinion);
        Assert.Equal(0, preview.Threshold);
        Assert.Equal(1, h.Run(AiWork.RequestAttack).Submitted);
        Assert.Equal(3, Assert.IsType<RequestAttackCommand>(Assert.Single(h.Commands)).TargetForceId);
    }

    [Theory]
    [InlineData(49, 12)]
    [InlineData(50, 11)]
    public void RequestScreensIntelligenceAndBreaksEqualDistanceByPolitics(int intelligence, int actor)
    {
        var h = new Harness(change: w => w with
        {
            Officers = w.Officers.Select(p => p.Id switch
            {
                1 => p with { Acted = true },
                11 => p with { BaseAbilities = p.BaseAbilities with { Intelligence = intelligence, Politics = 95 } },
                12 => p with { BaseAbilities = p.BaseAbilities with { Intelligence = 90, Politics = 49 } },
                _ => p
            }).ToImmutableArray()
        });
        Assert.Equal(1, h.Run(AiWork.RequestAttack).Submitted);
        Assert.Equal(actor, Assert.IsType<RequestAttackCommand>(Assert.Single(h.Commands)).OfficerId);
    }

    [Fact]
    public void AttackRequestUsesActualDistancePreferredEnvoyRatherThanPoliticalStandIn()
    {
        var content = Fixture();
        content = content with { Settlements = [content.Settlements[0] with { X = 0 }, .. content.Settlements.Skip(1),
            content.Settlements[0] with { Id = 4, X = 6, NameKey = "near" }],
            Officers = content.Officers.Select(p => p.State.Id == 12 ? p with { State = p.State with { SettlementId = 4 } } : p).ToArray(),
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3, [4] = 1 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three", [4] = "near" },
            Military = content.Military! with { Places = content.Military.Places.SetItem(0, new(1, new(2, 7), new(1, 1))).Add(new(4, new(32, 7), new(1, 1))) } };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.RequestAttack).Submitted);
        var command = Assert.IsType<RequestAttackCommand>(Assert.Single(h.Commands));
        Assert.Equal(12, command.OfficerId);
        Assert.Equal(3, command.TargetForceId);
        Assert.Equal(2, command.TargetSettlementId);
    }

}
