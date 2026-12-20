using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record IntelligenceEffectResolvedEvent(GameClock Clock, BattleSource Source, int TargetId, bool TargetIsSettlement,
    int TacticId, int Effect) : DomainEvent
{
    public int? ActorId { get; init; }
    public TacticOccurrence? Occurrence { get; init; }
}
public sealed record TacticMoraleChangedEvent(GameClock Clock, int TargetId, bool TargetIsSettlement, int Previous, int Current,
    int TacticId, TacticOccurrence Occurrence) : DomainEvent;
public sealed record TacticDefectionEvent(GameClock Clock, int ActorId, int TacticId, TacticOccurrence Occurrence,
    uint SourceGain, uint TargetLoss, int Effect) : DomainEvent;
public enum TacticPreventionReason { PassiveCounter, Formation }
public sealed record TacticSecondaryPreventedEvent(GameClock Clock, int ActorId, int TacticId,
    TacticOccurrence Occurrence, UnitCondition Condition, TacticPreventionReason Reason, int? ResponderId) : DomainEvent;

internal static class IntelligenceTactics
{
    internal static bool IsOffensive(TacticEffect effect) => effect is TacticEffect.Confusion or TacticEffect.Defection or
        TacticEffect.Illusion or TacticEffect.Taunt or TacticEffect.Sorcery or TacticEffect.Trap;

    internal static OfficerState[] Defenders(WorldMutation world, MilitaryOrder target) => target.UnitId is int unit
        ? world.ServingUnitMembers(unit).OrderBy(p => p.Id).ToArray()
        : world.ServingSettlementMembers(target.SettlementId!.Value).OrderBy(p => p.Id).ToArray();

    internal static (OfficerState[] Defenders, FormationRule? Formation, int? Owner, int? CounterId) Defense(
        WorldMutation world, MilitaryOrder target, TacticEffect effect, MilitaryRulebook military, TreasureRulebook treasures)
    {
        var defenders = Defenders(world, target);
        var unit = target.UnitId is int id ? world.Units[id] : null;
        var formation = unit is null ? null : military.EffectiveFormation(unit);
        int? owner = unit?.OwnerId ?? world.Settlements[target.SettlementId!.Value].OwnerId;
        int? counterId = null;
        if (owner is int force && formation?.BypassesPassiveCounters != true &&
            effect is TacticEffect.Confusion or TacticEffect.Trap)
        {
            var counter = effect == TacticEffect.Trap ? TacticEffect.CounterTrap : TacticEffect.CounterConfusion;
            counterId = MilitaryTactics.EquippedCounter(world, force, defenders, counter, military, treasures)?.Id;
        }
        return (defenders, formation, owner, counterId);
    }

    internal static int Effect(WorldMutation world, OfficerState actor, TacticRule tactic, MilitaryOrder target, SimulationRules rules)
    {
        bool confused = tactic.Effect == TacticEffect.Confusion;
        if (confused && target.UnitId is int id && world.Units[id].Condition == UnitCondition.HighSpirits) return 0;
        var (defenders, formation, owner, counterId) = Defense(world, target, tactic.Effect, rules.Military!, rules.Treasures);
        if (counterId is not null) return 0;
        var learnedCounterEffect = tactic.Effect == TacticEffect.Trap ? TacticEffect.CounterTrap : TacticEffect.CounterConfusion;
        bool learnedCounter = world.Companion.AdjustIntelligenceTacticSuccess && owner is int defenderOwner &&
            MilitaryTactics.HasEffect(world, defenderOwner, defenders.Select(p => p.Id), learnedCounterEffect, rules);
        int chance = TacticMath.IntelligenceSuccessChance(world.Abilities(actor).Intelligence,
            defenders.Select(p => world.Abilities(p).Intelligence).DefaultIfEmpty(0).Max(),
            world.Companion.AdjustIntelligenceTacticSuccess, learnedCounter);
        if (!TacticCombat.Roll(world, "military-tactic-intelligence", chance)) return 0;
        if (confused && TacticCombat.Roll(world, "military-tactic-formation-resistance", formation?.ConfusionResistanceChance ?? 0)) return 0;
        int category = tactic.Category!.Value;
        int proficiency = defenders.Select(p => p.TacticProficiencies[category]).DefaultIfEmpty(0).Max();
        return TacticCombat.Roll(world, "military-tactic-intelligence-reduction",
            Math.Max(0, (proficiency - actor.TacticProficiencies[category]) / 10)) ? 3 : 10;
    }

    internal static MilitaryOrder Resolve(WorldMutation world, BattleSource source, OfficerState actor, TacticRule tactic, MilitaryOrder primary,
        int primaryEffect, SimulationRules rules, List<DomainEvent> events, bool deferPrimaryDefeat = false)
    {
        var military = rules.Military!;
        List<MilitaryOrder> targets = [];
        bool SecondaryOpponent(int? owner) => MilitaryDiplomacy.AutomaticEnemy(world, source.Owner(world), owner);
        var effectArea = tactic.EffectArea;
        if (effectArea.Radius > 0 && tactic.Effect is TacticEffect.Illusion or TacticEffect.Sorcery)
        {
            bool expand = effectArea.Mode == TacticAreaMode.ExpandedSourceFootprint;
            var area = expand ? source.Area(world, military) : MilitaryCombat.TargetArea(world, primary, military);
            bool InRange(MapOccupancy target) => expand
                ? area.IntersectsExpanded(target, effectArea.Radius)
                : area.DistanceTo(target) <= effectArea.Radius;
            targets.AddRange(world.Units.Values.Where(u => u.Id != primary.UnitId && SecondaryOpponent(u.OwnerId) &&
                u.FormationId is not null && military.Formation(u).Combat is not null && InRange(MilitaryCombat.Area(u, military)))
                .OrderBy(u => u.Id).Select(u => new MilitaryOrder(MilitaryOrderKind.AttackUnit, null, null) { UnitId = u.Id }));
            if (tactic.AffectsFacilities)
                targets.AddRange(world.Settlements.Values.Where(s => s.Id != primary.SettlementId && !s.IsDestroyed && s.Facility?.BuilderUnitId is null &&
                    SecondaryOpponent(s.OwnerId) && military.TryPlace(s, out var p) && p.Combat is not null &&
                    InRange(military.BuildingArea(p))).OrderBy(s => s.Id)
                    .Select(s => new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, s.Id)));
        }
        HashSet<int> forces = [source.Owner(world)];
        // Area effects finish on the selected primary target, which owns the subsequent chain request.
        targets.Add(primary);
        List<int> defeatedSettlements = [];
        var learning = tactic.Effect == TacticEffect.Trap
            ? military.Tactics.Values.FirstOrDefault(t => t.Effect == TacticEffect.TrapSelection) ?? tactic : tactic;
        bool hasEffect = false;
        foreach (var target in targets)
        {
            int? owner = target.UnitId is int enemy ? world.Units[enemy].OwnerId : world.Settlements[target.SettlementId!.Value].OwnerId;
            if (owner is int force) forces.Add(force);
            int effect = target == primary ? primaryEffect : Effect(world, actor, tactic, target, rules);
            events.Add(new IntelligenceEffectResolvedEvent(world.Clock, source, target.UnitId ?? target.SettlementId!.Value,
                target.UnitId is null, tactic.Id, effect)
            { ActorId = actor.Id, Occurrence = TacticOccurrence.Capture(world, source, target, tactic, military, rules.Treasures) });
            if (effect == 0) continue;
            hasEffect = true;
            Apply(world, source, actor, tactic, target, effect, rules, events, defeatedSettlements, deferPrimaryDefeat && target == primary);
            var survivors = target.UnitId is int survived ? world.Units.TryGetValue(survived, out var survivor) && survivor.Soldiers > 0 && survivor.Morale > 0 :
                !MilitaryCombat.Defeated(world.Settlements[target.SettlementId!.Value]);
            var targetMembers = survivors ? Defenders(world, target) : [];
            if (learning.Selectable) BattleLearning.Learn(world, targetMembers, learning, events);
            var sourceMembers = source.IsCombatant(world) ? Defenders(world, source.IsSettlement ?
                new(MilitaryOrderKind.AttackSettlement, null, source.Id) : new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = source.Id }) : [];
            if (tactic.Effect == TacticEffect.Trap)
            {
                BattleLearning.Passive(world, targetMembers, TacticEffect.CounterTrap, military, events);
                BattleLearning.Passive(world, sourceMembers, TacticEffect.CounterTrap, military, events);
            }
            if (tactic.Effect is TacticEffect.Confusion or TacticEffect.Illusion &&
                targetMembers.Any(p => p.EquippedTacticId is int equipped && military.Tactics[equipped].Effect == TacticEffect.CounterConfusion))
            {
                BattleLearning.Passive(world, targetMembers, TacticEffect.CounterConfusion, military, events);
                BattleLearning.Passive(world, sourceMembers, TacticEffect.CounterConfusion, military, events);
            }
        }
        if (hasEffect && source.IsCombatant(world))
        {
            var sourceMembers = Defenders(world, source.IsSettlement ? new(MilitaryOrderKind.AttackSettlement, null, source.Id) :
                new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = source.Id });
            if (sourceMembers.Any(p => p.Id == actor.Id)) TacticCombat.Grow(world, sourceMembers, [actor.Id], learning, events);
        }
        if (!MilitaryCombat.IsDefeated(world, source))
            BattleAftermath.ResolveSettlementDefeats(world, defeatedSettlements, source, rules, events);
        GovernanceLifecycle.Reconcile(world, forces, rules, events, world.CurrentDateCountdownConsumed);
        ResolutionPipeline.CheckConquest(world, events);
        return primary;
    }

    private static void Apply(WorldMutation world, BattleSource source, OfficerState actor, TacticRule tactic, MilitaryOrder target,
        int effect, SimulationRules rules, List<DomainEvent> events, List<int> defeatedSettlements, bool deferDefeat)
    {
        var military = rules.Military!;
        int proficiency = actor.TacticProficiencies[tactic.Category!.Value];
        int intelligence = world.Abilities(actor).Intelligence;
        uint soldiers = target.UnitId is int enemy ? world.Units[enemy].Soldiers : world.Settlements[target.SettlementId!.Value].Soldiers;
        int morale = target.UnitId is int unit ? world.Units[unit].Morale : world.Settlements[target.SettlementId!.Value].Morale;
        void LowerMorale(bool sorcery)
        {
            var moraleOccurrence = TacticOccurrence.Capture(world, source, target, tactic, military, rules.Treasures);
            int current = morale - TacticMath.TauntMoraleLoss(proficiency, intelligence, tactic.Power, effect, morale, sorcery);
            if (target.UnitId is int taunted) world.Replace(world.Units[taunted] with { Morale = current });
            else world.Replace(world.Settlements[target.SettlementId!.Value] with { Morale = current });
            events.Add(new TacticMoraleChangedEvent(world.Clock, target.UnitId ?? target.SettlementId!.Value,
                target.UnitId is null, morale, current, tactic.Id, moraleOccurrence));
        }
        switch (tactic.Effect)
        {
            case TacticEffect.Confusion:
                MilitaryConditions.Confuse(world, target, TacticMath.ConfusionDays(proficiency, intelligence, effect,
                    world.Companion.ConfusionPowerAffectsDuration ? tactic.Power : null), events);
                BattleLearning.Passive(world, Defenders(world, target), TacticEffect.CounterConfusion, military, events);
                break;
            case TacticEffect.Taunt:
                LowerMorale(false);
                break;
            case TacticEffect.Defection:
                var occurrence = TacticOccurrence.Capture(world, source, target, tactic, military, rules.Treasures);
                uint loss = TacticMath.Defection(proficiency, intelligence, tactic.Power, effect, soldiers, target.UnitId is null);
                uint accepted = Math.Min(loss, UnitSoldierCapacity.Remaining(source.Soldiers(world), source.Capacity(world, rules)));
                int? cityId = target.UnitId is int targetUnit
                    ? military.RegionAt(world.Units[targetUnit].Position) is int region
                        ? Demobilization.City(world, region, rules.Personnel) : null
                    : Demobilization.City(world, target.SettlementId!.Value, rules.Personnel);
                if (cityId is null && target.UnitId is int displaced && world.Units[displaced].ServicePlaceId is int home)
                    cityId = Demobilization.City(world, home, rules.Personnel);
                if (cityId is int city)
                    Demobilization.Return(world, city, loss - accepted, "tactic-defection-demobilized",
                        target.UnitId ?? target.SettlementId!.Value, events);
                else loss = accepted;
                source.AddSoldiers(world, accepted);
                if (target.UnitId is int defected) world.Replace(world.Units[defected] with { Soldiers = soldiers - loss });
                else world.Replace(SiegeContributions.Credit(world,
                    world.Settlements[target.SettlementId!.Value] with { Soldiers = soldiers - loss }, source, loss));
                ResourceAccounts.Report(world, source.Account, ResourceKind.Soldiers, "tactic-defection",
                    target.UnitId ?? target.SettlementId, accepted, accepted, events);
                ResourceAccounts.Report(world, new(target.UnitId is null ? ResourceOwnerKind.Settlement : ResourceOwnerKind.Unit,
                    target.UnitId ?? target.SettlementId!.Value), ResourceKind.Soldiers, "tactic-defection", source.Id, -(long)loss, -(long)loss, events);
                events.Add(new TacticDefectionEvent(world.Clock, actor.Id, tactic.Id, occurrence, accepted, loss, effect));
                break;
            case TacticEffect.Illusion:
            case TacticEffect.Sorcery:
            case TacticEffect.Trap:
                uint damage = tactic.Effect == TacticEffect.Trap ? TacticMath.TrapDamage(proficiency, intelligence, tactic.Power, effect, soldiers) :
                    TacticMath.IllusionDamage(proficiency, intelligence, tactic.Power, effect, soldiers, tactic.Effect == TacticEffect.Sorcery);
                if (target.UnitId is int damaged)
                    MilitaryCombat.DamageUnit(world, world.Units[damaged], damage, military.CombatFormation(world.Units[damaged])!, source.Id, events, source.IsSettlement, tactic.Id, calculatedSoldierLoss: damage);
                else MilitaryCombat.DamageSettlement(world, world.Settlements[target.SettlementId!.Value], damage,
                    military.Place(world.Settlements[target.SettlementId.Value]).Combat!, source.Id, events, attackerIsSettlement: source.IsSettlement, tacticId: tactic.Id, calculatedSoldierLoss: damage);
                break;
            default:
                throw new InvalidOperationException("Not an offensive intelligence effect.");
        }
        if (tactic.Effect == TacticEffect.Sorcery && effect >= 10 && source.IsCombatant(world) &&
            (target.UnitId is int victimId ? world.Units[victimId] is { Soldiers: > 0, Morale: > 0 } :
             world.Settlements[target.SettlementId!.Value] is { OwnerId: not null } garrison && !MilitaryCombat.Defeated(garrison)))
        {
            int highest = Defenders(world, target).Select(p => world.Abilities(p).Intelligence).DefaultIfEmpty(0).Max();
            if (TacticCombat.Roll(world, "military-tactic-secondary", 150 - highest)) LowerMorale(true);
        }
        else ApplySecondary(world, source, actor, tactic, target, effect, rules, events);
        if (deferDefeat) return;
        if (target.UnitId is int id && world.Units[id] is var victim && (victim.Soldiers == 0 || victim.Morale == 0))
            BattleAftermath.TerminateUnit(world, id, MilitaryCombat.IsDefeated(world, source) ? null : source, rules, events);
        else if (target.UnitId is null && world.Settlements[target.SettlementId!.Value] is var place &&
            MilitaryCombat.Defeated(place))
            defeatedSettlements.Add(place.Id);
    }

    private static void ApplySecondary(WorldMutation world, BattleSource source, OfficerState actor, TacticRule tactic,
        MilitaryOrder target, int effect, SimulationRules rules, List<DomainEvent> events)
    {
        if (effect < 10 || target.UnitId is not int id || !world.Units.TryGetValue(id, out var unit) ||
            unit.Soldiers == 0 || unit.Morale == 0 || tactic.Effect is not (TacticEffect.Defection or TacticEffect.Trap or TacticEffect.Illusion)) return;
        var defenders = Defenders(world, target);
        if (defenders.Length == 0) return;
        var military = rules.Military!;
        var profile = military.EffectiveFormation(unit);
        bool illusion = tactic.Effect == TacticEffect.Illusion;
        bool checksCounter = illusion || !profile.BypassesPassiveCounters;
        var condition = tactic.Effect == TacticEffect.Defection ? UnitCondition.NoFormation : UnitCondition.Confused;
        void Prevent(TacticPreventionReason reason, int? responder) => events.Add(new TacticSecondaryPreventedEvent(
            world.Clock, actor.Id, tactic.Id, TacticOccurrence.Capture(world, source, target, tactic, military, rules.Treasures),
            condition, reason, responder));
        if (checksCounter && MilitaryTactics.EquippedCounter(world, unit.OwnerId, defenders,
            TacticEffect.CounterConfusion, military, rules.Treasures) is { } counter)
        {
            Prevent(TacticPreventionReason.PassiveCounter, counter.Id);
            return;
        }
        // Illusion checks the equipped counter first, then skips confusion on these formations.
        if (unit.Condition == UnitCondition.HighSpirits || illusion && profile.BypassesPassiveCounters) return;
        int chance = (illusion ? 150 : 130) - defenders.Max(p => world.Abilities(p).Intelligence);
        if (!TacticCombat.Roll(world, "military-tactic-secondary", chance)) return;
        if (TacticCombat.Roll(world, "military-tactic-secondary-formation", profile.ConfusionResistanceChance))
        {
            Prevent(TacticPreventionReason.Formation, unit.CommanderId);
            return;
        }
        int intelligence = world.Abilities(actor).Intelligence;
        int proficiency = actor.TacticProficiencies[tactic.Category!.Value];
        int days = tactic.Effect == TacticEffect.Trap
            ? TacticMath.ConfusionDays(proficiency, intelligence, effect)
            : TacticMath.DefectionOrIllusionDays(proficiency, intelligence);
        if (tactic.Effect == TacticEffect.Defection)
        {
            var next = MilitaryConditions.Apply(unit, UnitCondition.NoFormation, days);
            world.Replace(next);
            if (next.Condition != unit.Condition)
                events.Add(new BattleConditionChangedEvent(world.Clock, id, false, UnitCondition.NoFormation, next.ConditionDaysRemaining)
                { PreviousCondition = unit.Condition });
        }
        else MilitaryConditions.Confuse(world, target, days, events);
        BattleLearning.Passive(world, defenders, TacticEffect.CounterConfusion, military, events);
    }
}
