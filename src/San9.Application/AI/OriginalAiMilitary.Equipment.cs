using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private ImmutableDictionary<int, TacticSource> Skills(OfficerState person)
    {
        Refresh();
        if (!skills.TryGetValue(person.Id, out var available))
            skills[person.Id] = available = TacticAvailability.ForOfficer(person, Force, World.Treasures, Treasures);
        return available;
    }

    private bool HasTactic(OfficerState[] members, int required)
    {
        foreach (var officer in members)
            if (Skills(officer).ContainsKey(required)) return true;
        return false;
    }

    private TacticRule[] Tactics(OfficerState person)
    {
        var available = Skills(person);
        return rules.Tactics.Values.Where(t => t.Selectable && t.Category is 0 or 1 or 2 or 3 or 6 or 7 or 8 &&
            available.ContainsKey(t.Id)).OrderBy(t => t.Id).ToArray();
    }
    private TacticRule? Draw(IEnumerable<TacticRule> source)
    {
        var all = source.ToArray(); return all.Length == 0 ? null : all[random.Next(all.Length)];
    }
    private int? Tactic(OfficerState person, List<int> assigned, UnitState? target, bool slow, bool deployment, bool fallback, bool harbor)
    {
        var all = Tactics(person);
        TacticRule? Effect(TacticEffect effect) => all.FirstOrDefault(t => t.Effect == effect);
        bool Assigned(TacticEffect effect) => assigned.Any(id => rules.Tactics[id].Effect == effect);
        bool Equipped(params TacticEffect[] effects) => target is not null &&
            World.Officers.Any(p => p.UnitId == target.Id &&
                p.EquippedTacticId is int id && rules.Tactics.TryGetValue(id, out var tactic) && effects.Contains(tactic.Effect));
        if (fallback)
        {
            if (Effect(TacticEffect.Inspire) is { } inspire) return inspire.Id;
            var categories = new[] { 0, 1, 2, 3, 7, 8 }.Where(c => all.Any(t => t.Category == c))
                .OrderByDescending(c => person.TacticProficiencies[c]).ToArray();
            return categories.Length > 0 ? all.Where(t => t.Category == categories[0]).OrderByDescending(t => t.Id).First().Id : Draw(all)?.Id;
        }
        var rare = all.Where(t => t.Effect is TacticEffect.Sorcery or TacticEffect.Illusion or TacticEffect.Heal).ToArray();
        if (rare.Length > 0) return Draw(rare)!.Id;
        int chance = 2 * (Ability(person).Intelligence - Ability(person).War);
        var ordinary = all.Where(t => t.Effect is TacticEffect.Martial or TacticEffect.Illusion or TacticEffect.Heal or TacticEffect.Sorcery).ToArray();
        if (deployment)
        {
            if (Effect(TacticEffect.CounterTrap) is { } trap && !Assigned(TacticEffect.CounterTrap) && Equipped(TacticEffect.TrapSelection, TacticEffect.Trap) &&
                (slow || ordinary.Length == 0 || random.Percent(chance))) return trap.Id;
            if (Effect(TacticEffect.CounterConfusion) is { } counter && !Assigned(TacticEffect.CounterConfusion) &&
                Equipped(TacticEffect.Confusion, TacticEffect.Defection, TacticEffect.Illusion, TacticEffect.TrapSelection) &&
                (slow || ordinary.Length == 0 || random.Percent(chance))) return counter.Id;
            var strategic = new[] { TacticEffect.TrapSelection, TacticEffect.Defection, TacticEffect.Confusion, TacticEffect.Taunt }
                .Select(Effect).OfType<TacticRule>().ToArray();
            if (strategic.Length > 0 && (ordinary.Length == 0 || random.Percent(chance) || slow)) return strategic[0].Id;
            if (ordinary.Length > 0) return ordinary.OrderByDescending(t => t.Power)
                .ThenByDescending(t => person.TacticProficiencies[t.Category!.Value]).First().Id;
            return Draw(all.Where(t => t.Effect == TacticEffect.Inspire ||
                t.Effect is TacticEffect.CounterConfusion or TacticEffect.CounterTrap && !Assigned(t.Effect)))?.Id;
        }
        if (slow && harbor)
        {
            foreach (var effect in new[] { TacticEffect.CounterTrap, TacticEffect.CounterConfusion, TacticEffect.Defection,
                TacticEffect.Confusion, TacticEffect.TrapSelection, TacticEffect.Taunt })
                if (Effect(effect) is { } special && (effect is not (TacticEffect.CounterTrap or TacticEffect.CounterConfusion) || !Assigned(effect))) return special.Id;
        }
        var ranged = all.Where(t => t.Category is 2 or 3 && t.Effect == TacticEffect.Martial).ToArray();
        var strategicRandom = all.Where(t => t.Effect is TacticEffect.Confusion or TacticEffect.Defection ||
            t.Effect == TacticEffect.CounterConfusion && !Assigned(t.Effect)).ToArray();
        if (strategicRandom.Length > 0 && (ranged.Length == 0 || random.Percent(chance)))
            return Draw(strategicRandom)!.Id;
        if (ranged.Length > 0) return ranged.OrderByDescending(t => t.Power).First().Id;
        var subset = all.Where(t => t.Effect is TacticEffect.TrapSelection or TacticEffect.Taunt or TacticEffect.Inspire ||
            t.Effect == TacticEffect.CounterTrap && !Assigned(t.Effect)).ToArray();
        if (Ability(person).Intelligence > Ability(person).War && subset.Length > 0) return Draw(subset)!.Id;
        var remaining = ordinary.Concat(subset).Concat(all.Where(t => t.Effect == TacticEffect.CounterConfusion && !Assigned(t.Effect))).ToArray();
        if (remaining.Length == 0) return null;
        int maximumPower = remaining.Max(t => t.Power);
        return Draw(remaining.Where(t => t.Power == maximumPower))!.Id;
    }

    private (int Land, int? Naval)? Equipment(OfficerState[] people, IReadOnlyDictionary<int, int?> tactics,
        SettlementState? building, UnitState? target, Route route, bool deployment, bool fallback, long budget)
    {
        var land = AvailableFormations(people, false, budget);
        FormationRule? Role(OriginalAiFormationRole role) => Policy.Formations.TryGetValue(role, out int id) ? land.FirstOrDefault(f => f.Id == id) : null;
        FormationRule? First(params OriginalAiFormationRole[] roles) => roles.Select(Role).OfType<FormationRule>().FirstOrDefault();
        FormationRule? selected = null;
        var categories = tactics.Values.OfType<int>().Select(id => rules.Tactics[id].Category).ToArray();
        bool harbor = building is not null && rules.TryPlace(building, out var place) && place.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;
        if (fallback)
        {
            selected = Role(OriginalAiFormationRole.March);
            if (selected is null) return null;
        }
        else if (Force.IsBarbarian)
        {
            selected = land.FirstOrDefault(f => !f.IsCommon);
            if (selected is null) return null;
        }
        else if (deployment)
        {
            int f = categories.Count(c => c == 0), h = categories.Count(c => c == 1), b = categories.Count(c => c == 2), c = categories.Count(c => c == 3);
            if (f + h + b + c == 0) selected = Role(OriginalAiFormationRole.Defense);
            else if (h >= f && h >= h + b && h >= b + c && (target is null ||
                !World.Officers.Any(p => p.UnitId == target.Id && target.MemberPositions.TryGetValue(p.Id, out var position) && position.Rank == BattleRank.Front) ||
                World.Officers.Where(p => p.UnitId == target.Id).Max(p => Ability(p).War) < people.Max(p => Ability(p).War))) selected = Role(OriginalAiFormationRole.Cavalry);
            if (selected is null && b + c >= f && b + c >= h && b + c >= h + b) selected = Role(OriginalAiFormationRole.MixedRanged);
            if (selected is null && h + b >= f && h + b >= h && h + b >= b + c) selected = Role(OriginalAiFormationRole.Mobile);
            if (selected is null && f >= h && f >= h + b && f >= b + c)
                selected = Role(random.Next(2) == 0 ? OriginalAiFormationRole.Infantry : OriginalAiFormationRole.Envelopment);
        }
        else
        {
            if (!route.Obstacle && route.Slow && (harbor || route.Water))
                selected = Role(OriginalAiFormationRole.March);
            else
            {
                bool siege = route.Obstacle;
                if (!siege && building is not null && First(OriginalAiFormationRole.Elephant, OriginalAiFormationRole.Ram, OriginalAiFormationRole.Catapult) is not null)
                    foreach (var u in World.Units.Where(u => FieldUnit(u) && u.HasEnteredDailyCycle &&
                        ProjectedOrder(u) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: var targetId } &&
                        targetId == building.Id && Policy.Formations.Any(p =>
                            p.Key is OriginalAiFormationRole.Elephant or OriginalAiFormationRole.Ram && p.Value == u.FormationId)))
                        siege = random.Percent((500 - building.Durability) / 5);
                if (siege) selected = First(OriginalAiFormationRole.Elephant, OriginalAiFormationRole.Ram, OriginalAiFormationRole.Catapult);
            }
            if (selected is null)
            {
                if (categories.Contains(3)) selected = First(OriginalAiFormationRole.SiegeTower, OriginalAiFormationRole.Catapult, OriginalAiFormationRole.MixedRanged);
                else if (categories.Contains(2)) selected = First(OriginalAiFormationRole.SiegeTower, OriginalAiFormationRole.Catapult, OriginalAiFormationRole.Mobile);
            }
        }
        selected ??= deployment
            ? land.OrderByDescending(f => f.Combat is { } profile ? (long)profile.AgainstUnits + profile.Defense : 0).FirstOrDefault()
            : land.OrderByDescending(f => f.Combat?.AgainstGarrison ?? 0).FirstOrDefault();
        if (selected is null) return null;
        var water = AvailableFormations(people, true, budget - selected.DeploymentCost)
            .Where(f => rules.ValidFormationPair(selected.Id, f.Id)).ToArray();
        int? naval = !fallback && (route.Water || route.Slow && (deployment || harbor))
            ? Policy.NavalPriority.Select(id => water.FirstOrDefault(f => f.Id == id)).OfType<FormationRule>().FirstOrDefault()?.Id : null;
        naval ??= water.FirstOrDefault(f => f.Id == rules.BasicNavalFormationId)?.Id;
        if (Force.IsBarbarian && !fallback)
        {
            naval = water.FirstOrDefault(f => !f.IsCommon)?.Id;
            if (naval is null && rules.BasicNavalFormationId is not null) return null;
        }
        return naval is null && rules.BasicNavalFormationId is not null ? null : (selected.Id, naval);
    }

    private sealed record Sortie(DeployUnitCommand Command, Route Route);

    private Sortie? PlanSortie(SettlementState source, OfficerState[] people, uint soldiers, MilitaryOrder order,
        SettlementState? building, UnitState? target, bool deployment, bool fallback, int delay, long money)
    {
        var basic = Basic(people, fallback, money);
        if (basic is null) return null;
        var initial = RouteFrom(source, basic.Value.Land, basic.Value.Naval, order, Policies(fallback));
        if (initial is null) return null;
        bool harbor = building is not null && rules.TryPlace(building, out var place) &&
            place.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;
        var tactics = new Dictionary<int, int?>();
        var assigned = new List<int>();
        foreach (var p in people)
        {
            int? tactic = Tactic(p, assigned, target, initial.Slow, deployment, fallback, harbor || initial.Water);
            tactics.Add(p.Id, tactic); if (tactic is int id) assigned.Add(id);
        }
        var equipment = Equipment(people, tactics, building, target, initial, deployment, fallback, money);
        if (equipment is not { } pair) return null;
        var commander = Governance.SelectCommander(people, Abilities)!;
        uint available = Math.Min(soldiers, Capacity(commander));
        uint minimum = fallback ? 1u : deployment ? 8000u : MinimumAttack(source);
        Route? Check((int Land, int? Naval) formations, out uint amount)
        {
            amount = Math.Min(available, rules.Formations[formations.Land].SoldierCapacity);
            if (formations.Naval is int naval) amount = Math.Min(amount, rules.Formations[naval].SoldierCapacity);
            if (amount < minimum) return null;
            var path = RouteFrom(source, formations.Land, formations.Naval, order, Policies(fallback), amount);
            return order.Kind == MilitaryOrderKind.AttackSettlement && path is { HostileBuilding: true } ? null : path;
        }
        var route = Check(pair, out soldiers);
        if (!fallback && !Force.IsBarbarian && pair != basic.Value && (route is null ||
            route.Days > (building is null ? ResponseDays : PreferredDays(building)) &&
            route.Days - initial.Days >= ReinforcementWindow))
        {
            // Keep the siege formation for small delays. Compare one faster alternative without
            // consuming more tactics draws or giving up troops to save a few days.
            var alternative = Check(basic.Value, out uint other);
            if (alternative is not null && (route is null ||
                other >= soldiers && route.Days - alternative.Days >= ReinforcementWindow))
            {
                pair = basic.Value;
                soldiers = other;
                route = alternative;
            }
        }
        if (route is null) return null;
        if (!fallback)
        {
            int activeFormation = route.EndsOnWater && pair.Naval is int ship ? ship : pair.Land;
            FitMartialTactics(people, tactics, rules.Formations[activeFormation], target);
        }
        var ordered = people.OrderByDescending(p => Ability(p).War).ToArray();
        int start = Force.IsBarbarian ? 0 : Math.Clamp(Math.Max(0, 85 - Ability(ordered[0]).War) / 20, 0, 5 - ordered.Length);
        var formation = rules.Formations[pair.Land];
        var positions = ordered.Select((p, i) => (p.Id, Position: fallback ? SupportPosition(formation) : formation.Positions.IsEmpty
            ? new FormationPosition(i, (BattleRank)Math.Min(2, (start + i) / 2))
            : formation.Positions[Math.Min(start + i, formation.Positions.Length - 1)]))
            .ToImmutableDictionary(p => p.Id, p => p.Position);
        var command = (DeployUnitCommand)Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers, pair.Land, order)
            { NavalFormationId = pair.Naval, Tactics = tactics.ToImmutableDictionary(), Positions = positions,
                DepartureDelayDays = Math.Clamp(delay, 0, 9), Policies = Policies(fallback), ConfirmAttack = order.IsAttack });
        return new(command, route);
    }

    // Make a single pass after the final land/ship choice. Keep rare, passive and strategic
    // selections intact. If nothing fits the objective, keep the field tactic for a possible intercept.
    private void FitMartialTactics(OfficerState[] members, Dictionary<int, int?> choices,
        FormationRule formation, UnitState? target)
    {
        Span<int> counts = stackalloc int[9];
        counts.Clear();
        foreach (int? id in choices.Values)
            if (id is int tactic && rules.Tactics[tactic] is { Effect: TacticEffect.Martial, Category: int category })
                counts[category]++;
        bool water = target is not null && rules.Map.IsWater(target.Position);
        foreach (var person in members)
        {
            if (choices[person.Id] is not int previous || rules.Tactics[previous] is not
                { Effect: TacticEffect.Martial, Category: int current }) continue;
            int best = previous;
            long value = -1;
            foreach (int id in Skills(person).Keys)
            {
                if (!rules.Tactics.TryGetValue(id, out var tactic) ||
                    tactic is not { Selectable: true, Effect: TacticEffect.Martial, Category: 0 or 1 or 2 or 3 } ||
                    !rules.SupportsTactic(tactic, formation, engine.Companion) ||
                    target is null && (!tactic.AffectsFacilities || rules.TacticContactRange(tactic, formation, engine.Companion) is not null) ||
                    tactic.TargetTerrain != TacticTargetTerrain.Any &&
                        (target is null || water != (tactic.TargetTerrain == TacticTargetTerrain.Water))) continue;
                int category = tactic.Category.Value;
                int allies = counts[category] - (current == category ? 1 : 0);
                long score = (long)tactic.Power + Math.Min(2, allies) +
                    (formation.Tactics?.FavoredCategories.Contains(category) == true ? 2L : 0L);
                if (score > value || score == value && (id == previous || best != previous && id < best))
                {
                    value = score;
                    best = id;
                }
            }
            choices[person.Id] = best;
        }
    }

    private static FormationPosition SupportPosition(FormationRule formation)
    {
        if (formation.Positions.IsEmpty) return new(0, BattleRank.Middle);
        long center = (long)formation.Positions.Min(p => p.Column) + formation.Positions.Max(p => p.Column);
        return formation.Positions.OrderBy(p => Math.Abs(p.Row - (int)BattleRank.Middle))
            .ThenBy(p => Math.Abs(2L * p.Column - center)).ThenBy(p => p.Column).First();
    }
}
