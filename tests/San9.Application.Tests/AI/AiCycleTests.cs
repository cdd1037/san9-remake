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

namespace San9.Application.Tests.AI;

public sealed class AiCycleTests
{
    [Fact]
    public void GeographyReusePreservesResourceChangesButInvalidatesChangedFrontiers()
    {
        var content = G01ScenarioTests.Fixture() with { CityConnections = [new(1, 2), new(2, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2 }, RegionNameKeys = new() { [1] = "one", [2] = "two" } };
        var world = GameSession.Start(content, 190).Snapshot;
        var context = new TurnPlanningContext(content, null);
        var geography = context.Get(world);
        Assert.True(geography.Frontier(1, 1));
        Assert.True(geography.HasFrontierInCity(1, 1));
        var developed = world with { Settlements = world.Settlements.Select(s => s.Id == 1
            ? s with { Soldiers = s.Soldiers + 1000, Commerce = s.Commerce + 1, CommerceUsed = true } : s).ToArray() };
        Assert.Same(geography, context.Get(developed));
        Assert.True(geography.Frontier(1, 1));
        Assert.True(geography.HasFrontierInCity(1, 1));
        var captured = developed with { Settlements = developed.Settlements.Select(s => s.Id == 2
            ? s with { OwnerId = 1 } : s).ToArray() };
        var refreshed = context.Get(captured);
        Assert.NotSame(geography, refreshed);
        Assert.False(refreshed.Frontier(1, 1));
        Assert.False(refreshed.HasFrontierInCity(1, 1));
        Assert.True(geography.Frontier(1, 1));
        Assert.True(geography.HasFrontierInCity(1, 1));
    }

    [Fact]
    public void DomesticProjectionRefreshesAvailabilityAndAccountsAfterDevelopment()
    {
        var content = G01ScenarioTests.Fixture();
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(GameSession.Start(content, 190).Snapshot));
        var geography = new StrategicGeography(content, null, engine.Snapshot);
        var projection = new DomesticProjection(engine, content, 1, geography, true);
        var before = projection.Domestic();
        Assert.Same(before, projection.Domestic());
        var command = new DevelopCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence,
            new(1, 1, [1, 2, 3], DomesticActivity.Commerce));
        Assert.True(engine.Execute(new("player"), command).Submission.Accepted);
        var after = projection.Domestic();
        var fresh = new DomesticProjection(engine, content, 1, geography, true).Domestic();
        Assert.Equal(CanonicalJson.Text(fresh), CanonicalJson.Text(after));
        Assert.Empty(after.Sites.Single(s => s.Settlement.Id == 1).Settlement.OfficerIds);
        Assert.True(after.Money < before.Money);
        Assert.Equal(after.Sites.Single(s => s.Settlement.Id == 1).Settlement.Commerce, projection.Observe(1)!.Commerce);
        Assert.DoesNotContain(4, after.Abilities.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RationReserveRoundsEachGarrisonEvenWithoutAvailableWork(bool canHostPersons)
    {
        var content = G01ScenarioTests.Fixture();
        content = content with { Settlements = [content.Settlements[0] with { Soldiers = 1 }, content.Settlements[1],
            content.Settlements[0] with { Id = 3, Soldiers = 1, CanHostPersons = canHostPersons }] };
        var session = GameSession.Start(content, 190);
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(session.Snapshot));
        var input = new DomesticProjection(engine, content, 1,
            new(content, null, engine.Snapshot), true).Domestic();
        Assert.Equal(360, input.RationDemand); // Two daily rations for the 180 days until July.
        Assert.Equal(canHostPersons ? 2 : 1, input.Sites.Length);
    }

    [Fact]
    public void InvalidSavedPolicyIsReportedAsInvalidState()
    {
        var content = G01ScenarioTests.Fixture();
        var envelope = SaveService.Capture(GameSession.Start(content, 190));
        var state = envelope.Session.Ai;
        envelope = envelope with { Session = envelope.Session with { Ai = state with
            { Policy = state.Policy with { WorkRules = state.Policy.WorkRules.Remove(AiWork.Trade) } } } };
        var error = Assert.Throws<SaveException>(() => SaveService.Decode(CanonicalJson.Encode(envelope), content));
        Assert.Equal(SaveFailure.InvalidState, error.Failure);
    }

    [Fact]
    public void RestoreDropsOnlyObsoleteAiReferencesAndKeepsScheduling()
    {
        var content = G01ScenarioTests.Fixture();
        var envelope = SaveService.Capture(GameSession.Start(content, 190));
        var state = envelope.Session.Ai;
        var obsolete = state with
        {
            Policy = state.Policy with
            {
                DiplomacyFacilityPriorities = state.Policy.DiplomacyFacilityPriorities.Add(9999, 12),
                PreferredStrategyRulerIds = [1, 9999],
                Military = state.Policy.Military with { HarborReliefTacticId = 9999, SlowTerrainIds = [9999] }
            },
            Corps = [new(1, AiMode.TargetSettlement, null, 9999), new(9999, AiMode.General, null, null)]
        };
        var restored = SaveService.Decode(CanonicalJson.Encode(envelope with
        { Session = envelope.Session with { Ai = obsolete } }), content).Capture().Ai;
        Assert.Equal(state.Forces.ToArray(), restored.Forces.ToArray());
        Assert.Equal(state.NextSchedulingKey, restored.NextSchedulingKey);
        Assert.Equal(new[] { 1 }, restored.Policy.PreferredStrategyRulerIds.ToArray());
        Assert.Empty(restored.Policy.DiplomacyFacilityPriorities);
        Assert.Empty(restored.Policy.Military.SlowTerrainIds);
        Assert.Null(restored.Policy.Military.HarborReliefTacticId);
        Assert.Equal(new AiCorpsState(1, AiMode.General, null, null), Assert.Single(restored.Corps));
    }

    [Fact]
    public void FailedCompositeAdvanceRollsBackEconomicCommandsStrategyAndOperationIdentity()
    {
        var content = G01ScenarioTests.Fixture();
        var session = GameSession.Start(content, 190, world => new SimulationEngine(world, new FailingAdvanceRules()),
            playerForceController: ControllerKind.Automatic);
        var before = session.Capture();
        var request = session.Request(new AdvanceOperation());
        Assert.Throws<InvalidOperationException>(() => session.Apply(request));
        StateAssert.Equal(before, session.Capture());
        Assert.Empty(session.LastAiWork);
        Assert.Equal(before.NextOperationSequence, session.Request(new AdvanceOperation()).Sequence);
    }

    private sealed class FailingAdvanceRules : SimulationRules
    {
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events)
        {
            if (stage == ResolutionStage.BeforeDailyCommands) throw new InvalidOperationException("Injected failure after automatic orders.");
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public void TradeDefersOnlyTheCityDirectlyOnTheFrontier(bool direct, int first)
    {
        var basis = G01ScenarioTests.Fixture();
        var content = basis with
        {
            Settlements = [basis.Settlements[0] with { MerchantPresenceChance = 100 }, basis.Settlements[1],
                basis.Settlements[0] with { Id = 3, MerchantPresenceChance = 100 }],
            Officers = basis.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c.Id == 1
                ? c with { Treasury = new(100000, 0) } : c).ToArray() }
        };
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(GameSession.Start(content, 190).Snapshot));
        var input = new DomesticProjection(engine, content, 1, new(content, null, engine.Snapshot), true).Domestic();
        input = input with { Sites = [.. input.Sites.Select(s => s with
            { HasExpandedFrontier = s.Settlement.Id == 1, HasFrontierInCity = direct && s.Settlement.Id == 1 })] };
        var report = EconomyPlanner.Trade(1, 1, () => input, () => engine.Snapshot,
            (id, people, direction) => engine.GetFoodTradeQuote(1, id, people, direction),
            (id, _, _) => { Assert.Equal(first, id); return true; });
        Assert.Equal(1, report.Submitted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TradeConsumesRejectedOrEmptyCityAndContinuesWithoutPrivateResourceLoss(bool rejectFirst)
    {
        var content = G01ScenarioTests.Fixture();
        content = content with
        {
            Settlements = [content.Settlements[0] with { MerchantPresenceChance = 100 }, content.Settlements[1],
                content.Settlements[0] with { Id = 3, MerchantPresenceChance = 100 }],
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State with { SettlementId = 3 } } :
                o.State.Id == 1 && !rejectFirst ? o with { State = o.State with { BaseAbilities = o.State.BaseAbilities with { Politics = 1 } } } : o).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(100000, 0) } : c).ToArray() },
        };
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(GameSession.Start(content, 190).Snapshot));
        var geography = new StrategicGeography(content, null, engine.Snapshot);
        var projection = new DomesticProjection(engine, content, 1, geography, true);
        DomesticInputs Capture() => projection.Domestic();
        uint money = Capture().Money;
        int calls = 0;
        var report = EconomyPlanner.Trade(1, 2, Capture, () => engine.Snapshot,
            (place, people, direction) => engine.GetFoodTradeQuote(1, place, people, direction),
            (place, people, plan) =>
            {
                calls++;
                var before = engine.Snapshot;
                long sequence = before.Simulation.NextSequence;
                var result = engine.Execute(new(place == 1 ? "forged" : "player"),
                    new FoodTradeCommand(SimulationIdentity.Command(sequence, 1), 1, sequence, place, people, plan.Direction, plan.FoodAmount));
                if (place == 1) StateAssert.Equal(before, engine.Snapshot);
                return result.Submission.Accepted;
            });
        Assert.Equal(2, report.Attempts);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(rejectFirst ? 2 : 1, calls);
        Assert.Equal(rejectFirst ? 1 : 0, report.Rejected);
        Assert.Equal(rejectFirst ? 0 : 1, report.EmptyPlans);
        Assert.False(engine.Snapshot.Officers.Single(o => o.Id == 1).Acted);
        uint food = Capture().Food;
        Assert.True(food > 0);
        Assert.Equal(money - food, Capture().Money);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(100000, 0)]
    public void ACityWithoutAPreferredTraderCanStillBuyEmergencyRations(uint food, int trades)
    {
        var content = G01ScenarioTests.Fixture();
        content = content with
        {
            Settlements = content.Settlements.Select(s => s with { MerchantPresenceChance = 100 }).ToArray(),
            Officers = content.Officers.Select(o => o with
            {
                State = o.State with { BaseAbilities = o.State.BaseAbilities with { Politics = 9 } }
            }).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c with
                { Treasury = new(100000, food) }).ToArray() }
        };
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(GameSession.Start(content, 190).Snapshot));
        var projection = new DomesticProjection(engine, content, 1, new(content, null, engine.Snapshot), true);
        var report = EconomyPlanner.Trade(1, 1, projection.Domestic, () => engine.Snapshot,
            (place, people, direction) => engine.GetFoodTradeQuote(1, place, people, direction),
            (_, _, plan) => plan.Direction == FoodTradeDirection.Buy && plan.FoodAmount > 0);
        Assert.Equal(trades, report.Submitted);
    }

    [Fact]
    public void BarbarianControlKeepsItsOwnWorkOrderAndDoesNotSearchResidualPeople()
    {
        var content = G01ScenarioTests.Fixture();
        content = content with { Forces = content.Forces.Select(f => f.Id == 2 ? f with { IsBarbarian = true } : f).ToArray() };
        var session = GameSession.Start(content, 190);
        session.EndControl(new("player"));
        var result = session.EndControl(new("ai:2"));
        Assert.Contains(result.Events.OfType<DevelopmentCompletedEvent>(), e => e.Command.Activity == DomesticActivity.Train);
        Assert.DoesNotContain(result.Events.OfType<DevelopmentCompletedEvent>(), e => e.Command.Activity is DomesticActivity.Commerce or DomesticActivity.Cultivation or DomesticActivity.Patrol);
        Assert.DoesNotContain(session.Snapshot.Simulation.Tasks, t => t.ForceId == 2 && t.Kind == "personnel-search");
        var order = session.LastAiWork.Select(r => r.Work).ToArray();
        Assert.True(Array.IndexOf(order, AiWork.Train) < Array.IndexOf(order, AiWork.Recruit));
        Assert.Equal(AiWork.Residual, order[^1]);
    }

    [Fact]
    public void NoAvailablePeopleFinishAutomaticControlWithoutInventingCommands()
    {
        var content = G01ScenarioTests.Fixture();
        var session = GameSession.Start(content, 190);
        Assert.True(session.Develop(new(1, 1, [1, 2, 3], DomesticActivity.Commerce)).Accepted);
        session.ConfigureCompanion(new() { AllowDelegatedCorpsOrders = true, PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        long sequence = session.Snapshot.Simulation.NextSequence;
        session.EndControl(new("player"));
        Assert.Equal(sequence, session.Snapshot.Simulation.NextSequence);
        Assert.All(session.LastAiWork, r => Assert.Equal(0, r.Submitted));
        Assert.Equal(1, session.Snapshot.Simulation.ActiveControl);
    }

    [Fact]
    public void ProjectionUsesCurrentOwnAbilitiesAndIgnoresForeignPrivateResources()
    {
        var content = G01ScenarioTests.Fixture();
        var world = GameSession.Start(content, 190).Snapshot;
        world = world with { Officers = world.Officers.Select(o => o.Id == 2 ? o with { Injury = 7 } : o).ToArray() };
        var changed = world with { Corps = world.Corps.Select(c => c.OwnerId == 2 ? c with { Treasury = new(700000, 800000) } : c).ToArray(),
            Officers = world.Officers.Select(o => o.OwnerId == 2 ? o with { BaseAbilities = new(1, 1, 1, 1) } : o).ToArray() };
        var first = GameSession.EngineFactory(content)(WorldState.Restore(world));
        var second = GameSession.EngineFactory(content)(WorldState.Restore(changed));
        var corps = world.Corps.Single(c => c.Id == 1);
        var a = new DomesticProjection(first, content, corps.Id, new(content, null, world), true).Domestic();
        var b = new DomesticProjection(second, content, corps.Id, new(content, null, changed), true).Domestic();
        Assert.Equal(CanonicalJson.Text(a), CanonicalJson.Text(b));
        Assert.Equal(first.GetAbilities(first.Snapshot)[2], a.Abilities[2]);
        Assert.NotEqual(world.Officers.Single(o => o.Id == 2).BaseAbilities, a.Abilities[2]);
        Assert.DoesNotContain(4, a.Abilities.Keys);
    }

    [Theory]
    [InlineData(7, AiMode.NoFrontier)]
    [InlineData(8, AiMode.Domestic)]
    public void RetainedModeUsesOneStrictEightPercentUpdateDraw(int draw, AiMode expected)
    {
        var content = G01ScenarioTests.Fixture();
        var session = GameSession.Start(content, 190);
        var world = session.Snapshot;
        var state = session.Ai with { Corps = [new(1, AiMode.Domestic, null, null)] };
        int calls = 0;
        var random = new AiRandom(maximum => { Assert.Equal(100, maximum); calls++; return draw; });
        var result = StrategyPlanner.PrepareCorps(world, world.Corps.Single(c => c.Id == 1), state, new(content, null, world), random);
        Assert.Equal(expected, result.Mode);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ExplicitDelegationAndInvalidTargetsReplaceModeAndTargetAtomicallyWithoutUpdateRoll()
    {
        var content = G01ScenarioTests.Fixture();
        var session = GameSession.Start(content, 190);
        var world = session.Snapshot;
        var corps = world.Corps.Single(c => c.Id == 1) with { Delegation = new DomesticDelegation() };
        var state = session.Ai with { Corps = [new(1, AiMode.TargetForce, 2, null)] };
        var result = StrategyPlanner.PrepareCorps(world, corps, state, new(content, null, world),
            new AiRandom(_ => throw new InvalidOperationException("Explicit delegation must not roll.")));
        Assert.Equal(new AiCorpsState(1, AiMode.Domestic, null, null), result);
        var lost = world with { Forces = world.Forces.Select(f => f.Id == 2 ? f with { IsEliminated = true } : f).ToArray() };
        Assert.Equal(new AiCorpsState(1, AiMode.General, null, null), Assert.Single(state.Reconcile(lost).Corps));
    }

    [Theory]
    [InlineData(false, AiGroup.Unassigned, 2)]
    [InlineData(true, AiGroup.Unassigned, 3)]
    [InlineData(false, AiGroup.ReducedActivity, 1)]
    [InlineData(true, AiGroup.ReducedActivity, 2)]
    public void AttemptsKeepDifficultyAndGroupIndependent(bool advanced, AiGroup group, int expected)
    {
        Assert.Equal(expected, AiWorkGate.Attempts(new(0, 0, 3, true, true), advanced, group));
        Assert.Equal(1, AiWorkGate.Attempts(new(0, 0, 1, true, true), advanced, group));
    }

    [Fact]
    public void PrisonerReturnRunsEachXunAfterOpeningWaitForNewAndSavedStandardSchedules()
    {
        var start = new GameClock(190, 1, 1);
        var current = AiDefinition.Default.WorkRules[AiWork.ReturnPrisoner];
        foreach (var rule in new[] { current, new AiWorkRule(150, 30, 1, false, false) })
        {
            var effective = AiWorkGate.EffectiveRule(AiWork.ReturnPrisoner, rule);
            Assert.False(AiWorkGate.Calendar(new(190, 5, 21), start, 10, effective, false));
            foreach (int day in new[] { 1, 11, 21 })
                Assert.True(AiWorkGate.Calendar(new(190, 6, day), start, 10, effective, false));
        }
        var custom = current with { PeriodDays = 60 };
        Assert.False(AiWorkGate.Calendar(new(190, 7, 1), start, 10,
            AiWorkGate.EffectiveRule(AiWork.ReturnPrisoner, custom), false));
    }

    [Fact]
    public void OpeningWaitAndStableCalendarPhaseAreSeparate()
    {
        var start = new GameClock(190, 1, 1);
        var recruitment = new AiWorkRule(60, 0, 255, true, true);
        Assert.False(AiWorkGate.Calendar(new(190, 2, 21), start, 9001, recruitment, false));
        Assert.True(AiWorkGate.Calendar(new(190, 3, 1), start, 9001, recruitment, false));
        Assert.False(AiWorkGate.Calendar(new(190, 1, 21), start, 9001, recruitment, true));
        Assert.True(AiWorkGate.Calendar(new(190, 2, 1), start, 9001, recruitment, true));
        var periodic = new AiWorkRule(0, 30, 3, true, true);
        Assert.True(AiWorkGate.Calendar(start, start, 9, periodic, false));
        Assert.False(AiWorkGate.Calendar(start, start, 10, periodic, false));
        Assert.True(AiWorkGate.Calendar(new(190, 1, 21), start, 10, periodic, false));
        Assert.Equal(255, AiWorkGate.Attempts(recruitment, true, AiGroup.Unassigned));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ReadinessDoesNotIncreaseWithIdenticalPlaces(int count)
    {
        var places = Enumerable.Range(1, count).Select(id =>
            new SettlementState(id, 1, 0, 40, 100, 40, 400, 40, 100, 40, 100));
        Assert.Equal((40L, 40L), StrategyPlanner.Readiness(places));
    }

    [Fact]
    public void ReadinessUsesSeparateScopesAndTotalCapacityWeights()
    {
        SettlementState[] places =
        [
            new(1, 1, 0, 20, 100, 20, 100, 50, 100, 20, 100),
            new(2, 1, 0, 180, 300, 80, 900, 150, 300, 180, 300),
            new(3, 1, 0, 800, 1600, 50, 0, 0, 1000, 0, 1000) { Kind = SettlementKind.Facility }
        ];
        Assert.Equal((50L, 50L), StrategyPlanner.Readiness(places));
        Assert.Equal((100L, 50L), StrategyPlanner.Readiness([places[2]]));
        Assert.Equal((100L, 100L), StrategyPlanner.Readiness([]));
    }

    [Theory]
    [InlineData(49, 90, AiMode.Domestic)]
    [InlineData(50, 50, AiMode.General)]
    [InlineData(50, 49, AiMode.MilitaryPreparation)]
    [InlineData(51, 50, AiMode.General)]
    public void StrategyFallbackUsesStrictEconomyAndMilitaryThresholds(int economic, int military, AiMode expected)
    {
        var content = G01ScenarioTests.Fixture();
        content = content with { CityConnections = [new(1, 2)],
            RegionNameKeys = new() { [101] = "first", [102] = "second" }, RegionCityIds = new() { [101] = 1, [102] = 2 },
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Commerce = economic, MaxCommerce = 100,
                Cultivation = economic, MaxCultivation = 100, PublicOrder = economic * 10, Durability = military, MaxDurability = 100, Morale = military } : s).ToArray(),
            Information = content.Information with { Relations = [new(1, 2, 100)] } };
        var session = GameSession.Start(content, 190);
        foreach (int count in new[] { 1, 3 })
        {
            var world = session.Snapshot;
            var home = world.Settlements.Single(s => s.Id == 1);
            world = world with { Settlements = [.. world.Settlements,
                .. Enumerable.Range(3, count - 1).Select(id => home with { Id = id })] };
            var state = StrategyPlanner.PrepareGlobal(world, session.Ai);
            var result = StrategyPlanner.PrepareCorps(world, world.Corps.Single(c => c.OwnerId == 1), state,
                new(content, null, world), new(new StableRandom(42)));
            Assert.Equal(expected, result.Mode);
        }
    }

    [Theory]
    [InlineData(AiMode.Domestic, 49, 1)]
    [InlineData(AiMode.Domestic, 50, 1)]
    [InlineData(AiMode.Domestic, 51, 0)]
    [InlineData(AiMode.MilitaryPreparation, 49, 1)]
    [InlineData(AiMode.MilitaryPreparation, 50, 1)]
    [InlineData(AiMode.MilitaryPreparation, 51, 0)]
    public void MultiPlaceRetainedModeUsesNormalizedReadinessBeforeUpdateDraw(AiMode mode, int readiness, int expectedDraws)
    {
        var content = G01ScenarioTests.Fixture();
        var session = GameSession.Start(content, 190);
        var world = session.Snapshot;
        var home = world.Settlements.Single(s => s.Id == 1) with
        {
            Commerce = readiness, MaxCommerce = 100, Cultivation = readiness, MaxCultivation = 100,
            PublicOrder = readiness * 10, Durability = readiness, MaxDurability = 100, Morale = readiness
        };
        world = world with { Settlements = [.. world.Settlements.Where(s => s.Id != 1), home, home with { Id = 3 }] };
        var state = session.Ai with { Corps = [new(1, mode, null, null)] };
        int draws = 0;
        var result = StrategyPlanner.PrepareCorps(world, world.Corps.Single(c => c.Id == 1), state,
            new(content, null, world), new AiRandom(maximum => { Assert.Equal(100, maximum); draws++; return 8; }));
        Assert.Equal(expectedDraws, draws);
        Assert.Equal(expectedDraws > 0 ? mode : AiMode.NoFrontier, result.Mode);
    }

    [Fact]
    public void MultipleOpponentsUseTheActuallySortedEligibleTable()
    {
        var content = G01ScenarioTests.Fixture();
        content = content with
        {
            Forces = [.. content.Forces, new(3, "third", 3, 50), new(4, "fourth", 4, 50)],
            Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 3, OwnerId = 3 }, content.Settlements[0] with { Id = 4, OwnerId = 4 }],
            CityConnections = [new(1, 2), new(1, 3), new(1, 4)],
            RegionNameKeys = new() { [101] = "first", [102] = "second", [103] = "third", [104] = "fourth" },
            RegionCityIds = new() { [101] = 1, [102] = 2, [103] = 3, [104] = 4 },
            CityProvinceIds = new() { [1] = 1, [2] = 1, [3] = 1, [4] = 1 },
            Information = content.Information with { Corps = [.. content.Information.Corps,
                new(3, 3, null, new(10000, 10000)) { IsRoot = true }, new(4, 4, null, new(10000, 10000)) { IsRoot = true }],
                Relations = [new(1, 2, 50), new(1, 3, 0), new(1, 4, 40)] },
        };
        var session = GameSession.Start(content, 190);
        var world = session.Snapshot;
        var state = StrategyPlanner.PrepareGlobal(world, session.Ai);
        var result = StrategyPlanner.PrepareCorps(world, world.Corps.Single(c => c.OwnerId == 1), state,
            new(content, null, world), new(new StableRandom(42)));
        Assert.Equal(AiMode.TargetForce, result.Mode);
        Assert.Equal(3, result.TargetForceId);
        Assert.Null(result.TargetSettlementId);
    }

    [Fact]
    public void FamilyRankSnapshotSurvivesOffGatePreparationAndParameterRestore()
    {
        var content = G01ScenarioTests.Fixture();
        content = content with { AiPolicy = content.AiPolicy with { FamilyRankBonuses = ImmutableDictionary<int, int>.Empty.Add(99, 200), Advanced = false },
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { BloodlineId = 99 } } : o).ToArray() };
        var session = GameSession.Start(content, 190);
        var ranked = StrategyPlanner.PrepareGlobal(session.Snapshot, session.Ai);
        Assert.Equal(1, ranked.DiplomaticOrder[0]);
        var changed = session.Snapshot with { Clock = new(190, 1, 11), Forces = session.Snapshot.Forces.Select(f => f with { Trust = f.Id == 1 ? 0 : 100 }).ToArray() };
        var retained = StrategyPlanner.PrepareGlobal(changed, ranked);
        Assert.Equal(ranked.DiplomaticOrder, retained.DiplomaticOrder);
        Assert.Equal(ranked.RankedClock, retained.RankedClock);
        var saved = session.Capture() with { Ai = retained, World = changed with { Forces = session.Snapshot.Forces } };
        var restored = GameSession.Restore(content with { AiPolicy = AiDefinition.Default }, saved);
        Assert.False(restored.Ai.Policy.Advanced);
        Assert.Equal(200, restored.Ai.Policy.FamilyRankBonuses[99]);
        StateAssert.Equal(saved, restored.Capture());
    }

    [Fact]
    public void DelegatedCorpsSpendTheirOwnAccountWhileDirectPlayerCorpsRemainIdle()
    {
        var content = G01ScenarioTests.Fixture();
        content = content with
        {
            Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 3, CorpsId = 3 }],
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            Information = content.Information with { Corps = [.. content.Information.Corps,
                new(3, 1, 2, new(1000, 10000)) { Delegation = new DomesticDelegation() }] },
        };
        var session = GameSession.Start(content, 190);
        uint rootMoney = session.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money;
        var result = session.Apply(session.Request(new EndControlOperation()));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Contains(result.Events.OfType<DevelopmentCompletedEvent>(), e => e.Command.SettlementId == 3);
        Assert.DoesNotContain(result.Events.OfType<DevelopmentCompletedEvent>(), e => e.Command.SettlementId != 3);
        Assert.Equal(rootMoney, session.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        Assert.Equal(AiMode.Domestic, Assert.Single(session.Ai.Corps).Mode);
        Assert.All(session.LastAiWork, report => Assert.Equal(3, report.CorpsId));
    }

    [Fact]
    public void ProductionTradeRunsBeforeDomesticWorkAndFullCycleRestoresAndReplays()
    {
        var content = G01ScenarioTests.Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s with { MerchantPresenceChance = 100 }).ToArray(),
            AiPolicy = content.AiPolicy with { Advanced = true, WorkRules = content.AiPolicy.WorkRules.SetItem(AiWork.Trade, new(0, 0, 1, false, true)) },
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c with { Treasury = new(100000, 0) }).ToArray() } };
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic);
        var request = session.Request(new PrepareAdvanceOperation());
        var result = session.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.NotEmpty(result.Events.OfType<FoodTradeCompletedEvent>());
        Assert.All(session.LastAiWork.Where(r => r.Work == AiWork.Trade), r => Assert.Equal(1, r.Submitted));
        var beforeRepeat = session.Capture();
        Assert.Equal(SessionDisposition.AlreadyProcessed, session.Apply(request).Disposition);
        StateAssert.Equal(beforeRepeat, session.Capture());
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        session.AdvanceXun();
        restored.AdvanceXun();
        StateAssert.Equal(session.Capture(), restored.Capture());
    }

    [Theory]
    [InlineData(10000, 100, 8000, 8000)]
    [InlineData(10000, 2000, 8000, 0)]
    [InlineData(10000, 2000, 7999, 7500)]
    [InlineData(10000, 2000, 2999, 0)]
    public void TradeRetainsStrictReserveEndpointsAndFiveHundredRounding(uint money, uint food, uint limit, uint expected)
    {
        var input = new DomesticInputs(1, money, food, 0, 0, true, [], ImmutableDictionary<int, OfficerAbilities>.Empty);
        var plan = EconomyPlanner.TradeAmount(input, 1, limit, 0);
        Assert.Equal(expected, plan?.FoodAmount ?? 0);
    }

    [Theory]
    [InlineData(1400, 1500, 800)]
    [InlineData(4000, 375, 375)]
    [InlineData(4000, 2999, 1030)]
    [InlineData(1000, 3000, 0)]
    public void AShortageAllowsSmallPurchasesWithinTheQuoteAfterPayroll(uint money, uint quote, uint expected)
    {
        var input = new DomesticInputs(1, money, 1200, 1000, 2230, true, [], ImmutableDictionary<int, OfficerAbilities>.Empty);
        var purchase = EconomyPlanner.TradeAmount(input, 2, quote, 0);
        Assert.Equal(expected, purchase?.FoodAmount ?? 0);
    }

    [Fact]
    public void ZeroBalanceTradeKeepsSmallUnroundedQuantitiesAndPublicLimits()
    {
        var input = new DomesticInputs(1, 100, 0, 100, 101, true, [], ImmutableDictionary<int, OfficerAbilities>.Empty);
        Assert.Equal(new FoodTradePlan(FoodTradeDirection.Buy, 67), EconomyPlanner.TradeAmount(input, 2, 1000, 1000));
        input = input with { Money = 0, Food = 100 };
        Assert.Equal(new FoodTradePlan(FoodTradeDirection.Sell, 66), EconomyPlanner.TradeAmount(input, 2, 1000, 1000));
        Assert.Equal(30u, EconomyPlanner.TradeAmount(input, 2, 1000, 30)!.FoodAmount);
    }

    [Fact]
    public void ResidualAllFreeSourceLeavesBestAdjustedLeaderAndStopsWhenOnlyOneRemains()
    {
        var content = G01ScenarioTests.Fixture();
        content = content with { Settlements = content.Settlements.Select(s => s with { Morale = 100 }).ToArray() };
        var session = GameSession.Start(content, 190);
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(session.Snapshot));
        var corps = engine.Snapshot.Corps.Single(c => c.Id == 1);
        var geography = new StrategicGeography(content, null, engine.Snapshot);
        var input = new DomesticProjection(engine, content, corps.Id, geography, true).Domestic();
        var searches = new List<int>();
        var report = EconomyPlanner.Residual(1, false, 100, () => input, () => engine.Snapshot,
            _ => throw new InvalidOperationException(), (person, _) => { searches.Add(person); return false; }, id => input.Sites.FirstOrDefault(s => s.Settlement.Id == id)?.Settlement);
        Assert.Equal(new[] { 2, 3 }, searches);
        Assert.Equal(2, report.Attempts);
        input = input with { Sites = input.Sites.Select(s => s with { Settlement = s.Settlement with { OfficerIds = [1] } }).ToImmutableArray() };
        var singleWorld = engine.Snapshot with { Officers = engine.Snapshot.Officers.Where(o => o.OwnerId != 1 || o.Id == 1).ToArray() };
        report = EconomyPlanner.Residual(1, false, 100, () => input, () => singleWorld, _ => false, (_, _) => throw new InvalidOperationException(),
            id => input.Sites.FirstOrDefault(s => s.Settlement.Id == id)?.Settlement);
        Assert.Equal(AiWorkEnd.NoCandidates, report.End);
        Assert.Equal(0, report.Attempts);
    }
}
