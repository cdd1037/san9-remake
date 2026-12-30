using San9.Tests;
using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class FacilityCombatTests
{
    private static readonly CommandContext Player = new("player");

    private static SimulationEngine Engine(TacticEffect effect = TacticEffect.Martial, bool attacking = false,
        int injury = 0, int cooldown = 0, bool requiresEnabled = false, bool enabled = true, uint targetSoldiers = 10000,
        int confusion = 0, Action<MilitaryRulebook>? captureRules = null, bool area = false, int? vulnerableCategory = null,
        int opportunity = 100, int defensiveChance = 50, bool readyReserve = false, MapCell? targetCell = null)
    {
        bool support = effect is TacticEffect.Heal or TacticEffect.Inspire;
        var profile = new CombatProfile(0, 0, 0, 1000, 50);
        int width = targetCell is null ? 4 : 8, height = targetCell is null ? 1 : 5;
        var terrain = new int[width * height].ToImmutableArray();
        var military = new MilitaryRulebook(new(width, height, terrain, [new(0, 1, null)],
            [new(700, 5, 0, 100000, 1, new(1, 1), TravelMode.Land)
                { Combat = profile, Attack = new(1, false), Positions = San9.Tests.FormationTestData.Layout([BattleRank.Middle]),
                    MartialTacticVulnerabilities = vulnerableCategory is int weak ? [weak] : [] }],
            [new(1, new(7, 2), new(1, 1)) { FacilityTypeId = 8000, Combat = profile, Attack = new(1, false), EnabledTacticIds = enabled ? [9000] : [] },
                new(2, new(17, 2), new(1, 1)) { FacilityTypeId = 8001, Combat = profile },
                ..(area ? new BattlefieldPlace[] { new(3, new(9, 2), new(1, 1)) { FacilityTypeId = 8001, Combat = profile } } : [])])
        {
            Facilities = [new(8000, 0, 100, new(1, 1), 0, false, true, true, 100000, null, null, null, [])
                { Combat = profile, Attack = new(1, false), Tactics = new(opportunity, 3, requiresEnabled, [9000]) },
                new(8001, 0, 100, new(1, 1), 0, false, true, true, 100000, null, null, null, []) { Combat = profile }],
            DefensiveTacticChance = defensiveChance,
            Tactics = [new(9000, effect == TacticEffect.Martial ? 3 : 7, effect, effect == TacticEffect.Martial ? 1 : effect == TacticEffect.Taunt ? 0 : 10,
                15, 0, true, true, []) { EffectArea = effect == TacticEffect.Heal
                    ? new(TacticAreaMode.SourceCellDistance, 5, 2) : new(TacticAreaMode.FootprintDistance, area ? 3 : 0) },
                new(9100, 7, TacticEffect.Trap, 10, 9, 0, false, false, [])],
            BlockedCells = [new(2, 0)],
            Elevations = terrain, TrapTerrains = [new(0, effect == TacticEffect.TrapSelection ? 9100 : null, false)]
        });
        var state = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 100) { LeaderId = 11 }, new(2, 100) { LeaderId = 22 }],
            [new(1, 1, 10000, 100, 100, effect == TacticEffect.Inspire ? 79 : 100, 0, 0, 100, 0, 100)
                { ConfusionDaysRemaining = confusion, EnabledTacticIds = enabled ? [9000] : [] },
                new(2, 2, 10000, 100, 100, 100, 0, 0, 100, 0, 100),
                ..(area ? new SettlementState[] { new(3, 2, 1, 100, 100, 100, 0, 0, 100, 0, 100) } : [])],
            [new(11, 1, 1, new(200, 200, 100, 100), false) { Status = OfficerStatus.Ruler, IsCommander = true, Injury = injury, TacticCooldown = cooldown },
                new(12, 1, 1, new(200, 200, 100, 200), false)
                    { LearnedTactics = [9000], EquippedTacticId = 9000, TacticCooldown = readyReserve ? 0 : 100 },
                new(21, support ? 1 : 2, null, new(0, 0, 0, 0), false) { UnitId = 1, Injury = support ? 3 : 0 },
                new(22, 2, 2, new(70, 70, 70, 70), false) { Status = OfficerStatus.Ruler }],
            units: [new(1, support ? 1 : 2, targetCell is { } cell ? MapCoordinates.Center(cell) : new(8, 2), targetSoldiers)
                { FormationId = 700, Morale = support ? 79 : 100,
                CargoMoney = 50, CargoFood = 75,
                Wounded = support ? 100u : 40u, ServicePlaceId = 2, MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(21, BattleRank.Middle)),
                Condition = support ? UnitCondition.Confused : UnitCondition.Normal, ConditionDaysRemaining = support ? 100 : 0 }],
            controls: [new("player", attacking ? 2 : 1, ControllerKind.Player)], corps: [new San9.Core.Domain.CorpsState(1, 1, 11, new(10000, 100000)) { IsRoot = true }, new San9.Core.Domain.CorpsState(2, 2, 22, new(10000, 100000)) { IsRoot = true }]);
        var engine = new SimulationEngine(state, EconomyRulebook.Empty, PersonnelRulebook.Empty, TreasureRulebook.Empty, military: military);
        if (attacking)
            Assert.True(engine.Execute(Player, new OrderUnitCommand(Guid.NewGuid(), 2, 0, 1,
                new(MilitaryOrderKind.AttackSettlement, null, 1))).Submission.Accepted);
        captureRules?.Invoke(military);
        return engine;
    }

    private static AdvanceXunResult Advance(SimulationEngine engine) { engine.EndControl(Player); return engine.AdvanceXun(); }

    [Theory]
    [InlineData(true, 50, 49, true)]
    [InlineData(true, 50, 50, false)]
    [InlineData(false, 50, 50, true)]
    [InlineData(true, 0, 0, false)]
    [InlineData(true, 100, 99, true)]
    [InlineData(false, 0, 0, true)]
    public void DefensiveTacticUsesIndependentCounterEntranceBeforeBaseOpportunity(bool counter, int chance, int roll, bool fires)
    {
        MilitaryRulebook military = null!;
        var engine = Engine(captureRules: rules => military = rules, opportunity: 50, defensiveChance: chance);
        var m = WorldState.Restore(engine.Snapshot).BeginMutation();
        ulong state = TestSeeds.StateForRoll(roll);
        ulong baseState = TestSeeds.StateForRoll(0);
        m.SetSimulation(m.Simulation with { RandomStreams =
            [new("military-tactic-counter", state), new("military-facility-tactic-opportunity", baseState)] });
        List<DomainEvent> events = [];
        FacilityCombat.TryTactic(m, 1, new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 1 },
            new() { Military = military }, events, counter);
        Assert.Equal(fires, events.OfType<TacticActivatedEvent>().Any());
        Assert.Equal(fires ? 3 : 0, m.Officers[11].TacticCooldown);
        Assert.Equal(fires ? 3 : 0, m.Settlements[1].TacticCooldown);
        Assert.Equal(counter && chance is > 0 and < 100, m.Simulation.RandomStreams.Single(r => r.Name == "military-tactic-counter").State != state);
        Assert.Equal(!fires, m.Simulation.RandomStreams.Single(r => r.Name == "military-facility-tactic-opportunity").State == baseState);
    }

    [Theory]
    [InlineData(3, 15)]
    [InlineData(0, 10)]
    public void FacilityUsesTargetWeaknessForAuthoredCategory(int category, int expected)
    {
        var first = Advance(Engine(vulnerableCategory: category)).Events.OfType<TacticActivatedEvent>().First();
        Assert.True(first.SourceIsSettlement);
        Assert.Equal(expected, first.Effect);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FacilitySharesThreeDayCooldownAcrossOfficersAttackAndRetaliation(bool attacking)
    {
        var engine = Engine(attacking: attacking, readyReserve: true, defensiveChance: 100);
        var result = Advance(engine);
        var activations = result.Events.OfType<TacticActivatedEvent>().ToArray();
        Assert.Equal([1, 4, 7, 10], activations.Select(e => e.Clock.Day).ToArray());
        Assert.All(activations, e => { Assert.True(e.SourceIsSettlement); Assert.Equal(1, e.SourceId); Assert.Equal(11, Assert.Single(e.Participants).OfficerId); });
        Assert.Null(engine.Snapshot.Officers.Single(p => p.Id == 11).EquippedTacticId);
        Assert.True(engine.Snapshot.Units.Single().Soldiers < 10000);
        var facilityHits = result.Events.OfType<BattleDamageEvent>().Where(e => e.AttackerIsSettlement).ToArray();
        Assert.Equal((attacking ? 20 : 10) + activations.Length, facilityHits.Length);
        Assert.Equal(activations.Length, facilityHits.Count(e => e.TacticId is not null));
        Assert.Equal(attacking ? 20 : 10, facilityHits.Count(e => e.TacticId is null));
    }

    [Theory]
    [InlineData(10, 0, 0, false)]
    [InlineData(0, 100, 0, true)]
    [InlineData(0, 0, 100, false)]
    public void ReadyReserveBypassesCommanderCooldownButNotInjuryOrConfusion(int injury, int cooldown, int confusion, bool fires)
    {
        var result = Advance(Engine(injury: injury, cooldown: cooldown, confusion: confusion, readyReserve: true));
        var activations = result.Events.OfType<TacticActivatedEvent>().ToArray();
        Assert.Equal(fires, activations.Length > 0);
        Assert.All(activations, e => Assert.Equal(12, Assert.Single(e.Participants).OfficerId));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public void FixedAndEnabledProfilesHaveExplicitAvailability(bool required, bool enabled, bool fires)
    {
        var result = Advance(Engine(requiresEnabled: required, enabled: enabled));
        Assert.Equal(fires, result.Events.OfType<TacticActivatedEvent>().Any());
    }

    [Theory]
    [InlineData(TacticEffect.Confusion)]
    [InlineData(TacticEffect.Defection)]
    [InlineData(TacticEffect.Illusion)]
    [InlineData(TacticEffect.Sorcery)]
    [InlineData(TacticEffect.Taunt)]
    public void FacilityIntelligenceEffectsUseTheCommonStateAndSourceIdentity(TacticEffect effect)
    {
        var engine = Engine(effect);
        var result = Advance(engine);
        var resolved = Assert.Single(result.Events.OfType<IntelligenceEffectResolvedEvent>());
        Assert.Equal(new BattleSource(1, true), resolved.Source);
        Assert.Equal(10, resolved.Effect);
        if (effect == TacticEffect.Confusion) Assert.True(engine.Snapshot.Units.Single().ConditionDaysRemaining > 0);
        else if (effect == TacticEffect.Taunt) Assert.True(engine.Snapshot.Units.Single().Morale < 100);
        else Assert.True(engine.Snapshot.Units.Single().Soldiers < 10000);
        if (effect == TacticEffect.Defection) Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers > 10000);
    }

    [Theory]
    [InlineData(4, 4, true)]
    [InlineData(6, 0, false)]
    public void FacilityHealCanActivateBeyondTheActualHealingArea(int dx, int dy, bool heals)
    {
        MilitaryRulebook military = null!;
        var engine = Engine(TacticEffect.Heal, captureRules: rules => military = rules, targetCell: new(1 + dx, dy));
        var world = WorldState.Restore(engine.Snapshot).BeginMutation();
        List<DomainEvent> events = [];
        Assert.True(FacilityCombat.TryTactic(world, 1, null, new() { Military = military }, events));
        Assert.Equal(heals, events.OfType<TacticHealingEvent>().Any());
    }

    [Theory]
    [InlineData(TacticEffect.Heal)]
    [InlineData(TacticEffect.Inspire)]
    public void FacilitySupportNeedsNoEnemyAndPreservesSourceIdentity(TacticEffect effect)
    {
        var engine = Engine(effect);
        var result = Advance(engine);
        Assert.Single(result.Events.OfType<TacticActivatedEvent>());
        if (effect == TacticEffect.Heal)
        {
            Assert.Equal(new BattleSource(1, true), Assert.Single(result.Events.OfType<TacticHealingEvent>()).Source);
            Assert.Equal(UnitCondition.Normal, engine.Snapshot.Units.Single().Condition);
            Assert.Equal(0, engine.Snapshot.Officers.Single(p => p.Id == 21).Injury);
        }
        else
        {
            var change = Assert.Single(result.Events.OfType<TacticMoraleChangedEvent>());
            Assert.True(change.TargetIsSettlement);
            Assert.Equal(1, change.TargetId);
            Assert.Equal(100, engine.Snapshot.Settlements.Single(s => s.Id == 1).Morale);
            Assert.DoesNotContain(result.Events.OfType<TacticMoraleChangedEvent>(), e => !e.TargetIsSettlement);
        }
    }

    [Fact]
    public void FacilityVictoryWithMatchingUnitAndSettlementIdsReceivesPrisonerWoundedAndCargoOnce()
    {
        var engine = Engine(targetSoldiers: 1);
        var result = Advance(engine);
        var ended = Assert.Single(result.Events.OfType<UnitTerminatedEvent>());
        Assert.Equal(UnitTerminationReason.Defeated, ended.Reason);
        Assert.Equal(new BattleSource(1, true), ended.Winner);
        Assert.Empty(engine.Snapshot.Units);
        var prisoner = engine.Snapshot.Officers.Single(p => p.Id == 21);
        Assert.Equal(OfficerStatus.Captive, prisoner.Status);
        Assert.Equal(1, prisoner.SettlementId);
        Assert.Null(prisoner.UnitId);
        Assert.True(engine.Snapshot.Settlements.Single(s => s.Id == 1).Wounded > 0);
        Assert.Contains(result.Events.OfType<ResourceChangedEvent>(), e => e.Reason == "defeated-cargo" &&
            e.Account == new ResourceAccount(ResourceOwnerKind.Corps, 1) && e.Resource == ResourceKind.Money && e.Actual == 50);
        Assert.Contains(result.Events.OfType<ResourceChangedEvent>(), e => e.Reason == "defeated-cargo" &&
            e.Account == new ResourceAccount(ResourceOwnerKind.Corps, 1) && e.Resource == ResourceKind.Food && e.Actual == 75);
        Assert.DoesNotContain(Advance(engine).Events.OfType<UnitTerminatedEvent>(), e => e.UnitId == 1);
    }

    [Fact]
    public void FacilityTrapUsesConcreteTerrainEffectCooldownAndSelectionGrowth()
    {
        var engine = Engine(TacticEffect.TrapSelection);
        var result = Advance(engine);
        var activations = result.Events.OfType<TacticActivatedEvent>().ToArray();
        Assert.Equal([1, 10], activations.Select(e => e.Clock.Day).ToArray());
        Assert.All(activations, e => Assert.Equal(9100, e.TacticId));
        Assert.Equal(9, engine.Snapshot.Settlements.Single(s => s.Id == 1).TacticCooldown);
        Assert.True(engine.Snapshot.Units.Single().Soldiers < 10000);
        Assert.DoesNotContain(9100, engine.Snapshot.Officers.Single(p => p.Id == 11).LearnedTactics);
        Assert.Equal(6, engine.Snapshot.Officers.Single(p => p.Id == 11).TacticProficiencies[7]);
    }

    [Theory]
    [InlineData(TacticEffect.Illusion)]
    [InlineData(TacticEffect.Sorcery)]
    public void FacilityAreaDamageKeepsCreditButNeedsGroundTroopsToOccupy(TacticEffect effect)
    {
        var engine = Engine(effect, area: true);
        var result = Advance(engine);
        Assert.Empty(result.Events.OfType<SettlementCapturedEvent>());
        var place = engine.Snapshot.Settlements.Single(s => s.Id == 3);
        Assert.Equal(2, place.OwnerId);
        Assert.Equal(0u, place.Soldiers);
        Assert.Equal(1, place.SiegeContributions![1].Score);
        Assert.Empty(place.SiegeContributions[1].Units);
        Assert.Contains(result.Events.OfType<IntelligenceEffectResolvedEvent>(), e => e.TargetIsSettlement && e.TargetId == 3 && e.Effect == 10);
    }

    [Fact]
    public void RestorePreservesFacilityCooldownAndAllSubsequentEffects()
    {
        MilitaryRulebook? rules = null;
        var engine = Engine(captureRules: r => rules = r);
        Advance(engine);
        var restored = new SimulationEngine(WorldState.Restore(engine.CaptureStableState()), EconomyRulebook.Empty,
            PersonnelRulebook.Empty, TreasureRulebook.Empty, military: rules);
        EventAssert.Equal(Advance(engine).Events, Advance(restored).Events);
        StateAssert.Equal(engine.Snapshot, restored.Snapshot);
    }
    [Theory]
    [InlineData(12, 0, true)]
    [InlineData(12, 100, true)]
    [InlineData(null, 0, false)]
    public void AppointedCommanderSuppliesHealthGateWhileBestReadyOfficerCasts(int? appointed, int cooldown, bool fires)
    {
        MilitaryRulebook military = null!;
        var engine = Engine(captureRules: rules => military = rules);
        var snapshot = engine.Snapshot with { Officers = engine.Snapshot.Officers.Select(p => p with
            { IsCommander = p.Id == appointed, TacticCooldown = p.Id == appointed ? cooldown : 0 }).ToArray() };
        var mutation = WorldState.Restore(snapshot).BeginMutation();
        List<DomainEvent> events = [];
        FacilityCombat.TryTactic(mutation, 1, new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 1 },
            new SimulationRules { Military = military }, events);
        var activations = events.OfType<TacticActivatedEvent>().ToArray();
        if (fires) Assert.Equal(11, Assert.Single(Assert.Single(activations).Participants).OfficerId);
        else Assert.Empty(activations);
    }

    [Theory]
    [InlineData(TacticEffect.Martial, 11, 3)]
    [InlineData(TacticEffect.Taunt, 12, 7)]
    [InlineData(TacticEffect.Inspire, 12, 7)]
    [InlineData(TacticEffect.Heal, 12, 7)]
    public void FacilityAndBestCasterShareEffectiveIntervalEvenWithReadyReserve(TacticEffect effect, int firstActor, int days)
    {
        MilitaryRulebook military = null!;
        var engine = Engine(effect, readyReserve: true, captureRules: rules => military = rules);
        var mutation = WorldState.Restore(engine.Snapshot).BeginMutation(companion: new() { HalveFacilityIntelligenceCooldown = true });
        mutation.Replace(mutation.Officers[12] with { BaseAbilities = new(200, 300, 100, 200) });
        List<DomainEvent> events = [];
        var rules = new SimulationRules { Military = military };
        MilitaryOrder? target = effect is TacticEffect.Heal or TacticEffect.Inspire
            ? null : new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 1 };
        Assert.True(FacilityCombat.TryTactic(mutation, 1, target, rules, events));
        Assert.Equal(firstActor, Assert.Single(Assert.Single(events.OfType<TacticActivatedEvent>()).Participants).OfficerId);
        Assert.Equal(days, mutation.Settlements[1].TacticCooldown);
        Assert.Equal(days, mutation.Officers[firstActor].TacticCooldown);
        Assert.Equal(0, mutation.Officers[firstActor == 11 ? 12 : 11].TacticCooldown);
        events.Clear();
        var streams = mutation.Simulation.RandomStreams;
        Assert.False(FacilityCombat.TryTactic(mutation, 1, target, rules, events, counter: true));
        Assert.Equal(streams, mutation.Simulation.RandomStreams);
        Assert.Empty(events);
        MilitaryTactics.TickCooldowns(mutation);
        Assert.Equal(days - 1, mutation.Settlements[1].TacticCooldown);
        Assert.Equal(days - 1, mutation.Officers[firstActor].TacticCooldown);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("removed")]
    [InlineData("range")]
    [InlineData("friendly")]
    [InlineData("disabled")]
    [InlineData("support-empty")]
    public void UnavailableTacticOrTargetDoesNotConsumeOpportunityOrCooldown(string reason)
    {
        MilitaryRulebook military = null!;
        var engine = Engine(effect: reason == "support-empty" ? TacticEffect.Inspire : TacticEffect.Martial,
            requiresEnabled: reason == "disabled", enabled: reason != "disabled", captureRules: rules => military = rules);
        var mutation = WorldState.Restore(engine.Snapshot).BeginMutation();
        if (reason == "removed") mutation.RemoveUnit(1);
        if (reason == "range") mutation.Replace(mutation.Units[1] with { Position = new(12, 2) });
        if (reason == "friendly") mutation.Replace(mutation.Units[1] with { OwnerId = 1 });
        if (reason == "support-empty") mutation.Replace(mutation.Settlements[1] with { Morale = 100 });
        var randomBefore = mutation.Simulation.RandomStreams;
        var officersBefore = mutation.Officers;
        List<DomainEvent> events = [];
        FacilityCombat.TryTactic(mutation, 1, reason is "missing" or "support-empty" ? null :
            new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 1 }, new() { Military = military }, events);
        Assert.Empty(events);
        Assert.Equal(randomBefore, mutation.Simulation.RandomStreams);
        Assert.Same(officersBefore, mutation.Officers);
        Assert.Equal(0, mutation.Settlements[1].TacticCooldown);
    }
}
