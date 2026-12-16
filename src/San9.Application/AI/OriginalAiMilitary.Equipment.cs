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

    private FormationRule? DeploymentFormation(FormationRule[] land, OfficerState[] people,
        List<int> assigned, UnitState? target, bool fallback)
    {
        FormationRule? Role(OriginalAiFormationRole role) => Policy.Formations.TryGetValue(role, out int id) ? land.FirstOrDefault(f => f.Id == id) : null;
        if (fallback) return Role(OriginalAiFormationRole.March);
        if (Force.IsBarbarian) return land.FirstOrDefault(f => !f.IsCommon);
        FormationRule? selected = null;
        var categories = assigned.Select(id => rules.Tactics[id].Category).ToArray();
        int f = categories.Count(c => c == 0), h = categories.Count(c => c == 1), b = categories.Count(c => c == 2), c = categories.Count(c => c == 3);
        if (f + h + b + c == 0) selected = Role(OriginalAiFormationRole.Defense);
        else if (h >= f && h >= h + b && h >= b + c && (target is null ||
            !World.Officers.Any(p => p.UnitId == target.Id && target.MemberPositions.TryGetValue(p.Id, out var position) && position.Rank == BattleRank.Front) ||
            World.Officers.Where(p => p.UnitId == target.Id).Max(p => Ability(p).War) < people.Max(p => Ability(p).War))) selected = Role(OriginalAiFormationRole.Cavalry);
        if (selected is null && b + c >= f && b + c >= h && b + c >= h + b) selected = Role(OriginalAiFormationRole.MixedRanged);
        if (selected is null && h + b >= f && h + b >= h && h + b >= b + c) selected = Role(OriginalAiFormationRole.Mobile);
        if (selected is null && f >= h && f >= h + b && f >= b + c)
            selected = Role(random.Next(2) == 0 ? OriginalAiFormationRole.Infantry : OriginalAiFormationRole.Envelopment);
        return selected ?? land.MaxBy(f => f.Combat is { } profile ? (long)profile.AgainstUnits + profile.Defense : 0);
    }

    private (int Land, int? Naval)? Pair(OfficerState[] people, FormationRule selected, long budget,
        bool preferNaval, bool fallback)
    {
        var water = AvailableFormations(people, true, budget - selected.DeploymentCost)
            .Where(f => rules.ValidFormationPair(selected.Id, f.Id)).ToArray();
        int? naval = preferNaval
            ? Policy.NavalPriority.Select(id => water.FirstOrDefault(f => f.Id == id)).OfType<FormationRule>().FirstOrDefault()?.Id : null;
        naval ??= water.FirstOrDefault(f => f.Id == rules.BasicNavalFormationId)?.Id;
        if (Force.IsBarbarian && !fallback)
        {
            naval = water.FirstOrDefault(f => !f.IsCommon)?.Id;
            if (naval is null && rules.BasicNavalFormationId is not null) return null;
        }
        return naval is null && rules.BasicNavalFormationId is not null ? null : (selected.Id, naval);
    }

    private sealed record Sortie(DeployUnitCommand Command, Route Route, bool Occupation);

    private Sortie? PlanSortie(SettlementState source, OfficerState[] people, uint soldiers, MilitaryOrder order,
        SettlementState? building, UnitState? target, bool deployment, bool fallback, int delay, long money,
        AssaultWave wave = default, WorldPosition? waypoint = null)
    {
        var basic = Basic(people, fallback, money);
        if (basic is null) return null;
        Route? Approach(int landId, int? ship, uint troops) => waypoint is { } via
            ? Via(source, landId, ship, order, troops, via)
            : RouteFrom(source, landId, ship, order, Policies(fallback), troops);
        var initial = Approach(basic.Value.Land, basic.Value.Naval, waypoint is null ? 1 : soldiers);
        if (initial is null) return null;
        bool harbor = building is not null && rules.TryPlace(building, out var place) &&
            place.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;
        var tactics = new Dictionary<int, int?>();
        var assigned = new List<int>();
        foreach (var p in people)
        {
            int? tactic = Tactic(p, assigned, target, initial.Slow, deployment, fallback, harbor || initial.EndsOnWater);
            tactics.Add(p.Id, tactic); if (tactic is int id) assigned.Add(id);
        }
        var land = AvailableFormations(people, false, money);
        var commander = Governance.SelectCommander(people, Abilities)!;
        uint available = Math.Min(soldiers, Capacity(commander));
        uint minimum = fallback ? 1u : deployment ? 8000u : MinimumAttack(source);
        Route? Check((int Land, int? Naval) formations, out uint amount)
        {
            amount = Math.Min(available, rules.Formations[formations.Land].SoldierCapacity);
            if (formations.Naval is int naval) amount = Math.Min(amount, rules.Formations[naval].SoldierCapacity);
            if (amount < minimum) return null;
            var path = Approach(formations.Land, formations.Naval, amount);
            return order.Kind == MilitaryOrderKind.AttackSettlement && path is { HostileBuilding: true } ? null : path;
        }
        var equipment = order.Kind == MilitaryOrderKind.AttackSettlement && !Force.IsBarbarian && !initial.Obstacle &&
            building is { Soldiers: 0, CanHostPersons: true } && building.Facility?.BuilderUnitId is null
            ? OccupationPair(people, land, building, initial, available, money) : null;
        bool triedOccupation = equipment.HasValue;
        var route = equipment is { } fast ? Check(fast, out soldiers) : null;
        bool occupation = route is { Obstacle: false } && building is not null &&
            (building.OwnerId is null || Defense(building, route.Days) == 0);
        if (!occupation)
        {
            var (primary, alternate, fastest) = !fallback && !deployment && !Force.IsBarbarian && building is not null
                ? AttackFormations(land, assigned, building, initial, harbor, wave, available)
                : (DeploymentFormation(land, people, assigned, target, fallback), null, null);
            if (primary is null) return null;
            bool preferNaval = !fallback && (initial.Water || initial.Slow && (deployment || harbor));
            equipment = Pair(people, primary, money, preferNaval, fallback);
            route = equipment is { } first ? Check(first, out soldiers) : null;
            int preferred = building is null ? ResponseDays : PreferredDays(building);
            bool delayed = route is not null && route.Days > preferred && route.Days - initial.Days >= ReinforcementWindow;
            if (!triedOccupation && !fallback && !Force.IsBarbarian && (route is null || delayed || wave.Miss(route.Days) > 0))
            {
                if (fastest is not null && fastest.SoldierCapacity >= soldiers && route is not null &&
                    (delayed || alternate is not null && wave.StillLate(route.Days, primary, alternate)))
                    alternate = fastest;
                // A different land formation can leave a different budget for the ship.
                var second = alternate is not null && alternate.Id != primary.Id
                    ? Pair(people, alternate, money, preferNaval, false) ?? basic : basic;
                if (second is { } other && other != equipment && Check(other, out uint amount) is { } alternative &&
                    (route is null || amount >= soldiers && (wave.Miss(alternative.Days) < wave.Miss(route.Days) ||
                        delayed && wave.Miss(alternative.Days) == wave.Miss(route.Days) &&
                        route.Days - alternative.Days >= ReinforcementWindow)))
                {
                    equipment = other;
                    soldiers = amount;
                    route = alternative;
                }
            }
        }
        if (route is null || equipment is not { } pair) return null;
        var ordered = people.OrderByDescending(p => Ability(p).War).ToArray();
        var formation = rules.Formations[pair.Land];
        int slots = formation.Positions.IsEmpty ? formation.OfficerCapacity : formation.Positions.Length;
        int start = Force.IsBarbarian ? 0 : Math.Clamp(Math.Max(0, 85 - Ability(ordered[0]).War) / 20, 0, Math.Max(0, slots - ordered.Length));
        var positions = ordered.Select((p, i) => (p.Id, Position: fallback && people.Length == 1 ? SupportPosition(formation) : formation.Positions.IsEmpty
            ? new FormationPosition(i, (BattleRank)Math.Min(2, (start + i) / 2))
            : formation.Positions[Math.Min(start + i, formation.Positions.Length - 1)]))
            .ToImmutableDictionary(p => p.Id, p => p.Position);
        if (!fallback)
        {
            int activeFormation = route.EndsOnWater && pair.Naval is int ship ? ship : pair.Land;
            FitMartialTactics(people, tactics, rules.Formations[activeFormation], positions, target);
        }
        var command = (DeployUnitCommand)Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers, pair.Land, order)
            { NavalFormationId = pair.Naval, Tactics = tactics.ToImmutableDictionary(), Positions = positions, Waypoint = waypoint,
                DepartureDelayDays = Math.Clamp(delay, 0, 9), Policies = Policies(fallback), ConfirmAttack = order.IsAttack });
        return new(command, route, occupation);
    }

    private static FormationPosition SupportPosition(FormationRule formation)
    {
        if (formation.Positions.IsEmpty) return new(0, BattleRank.Middle);
        long center = (long)formation.Positions.Min(p => p.Column) + formation.Positions.Max(p => p.Column);
        return formation.Positions.OrderBy(p => Math.Abs(p.Row - (int)BattleRank.Middle))
            .ThenBy(p => Math.Abs(2L * p.Column - center)).ThenBy(p => p.Column).First();
    }
}
