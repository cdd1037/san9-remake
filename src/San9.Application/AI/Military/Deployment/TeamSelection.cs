using San9.Core.Domain;

namespace San9.Application.AI.Military.Deployment;

// Members are already committed (normally just the commander). A scheduled column has no open seats.
internal readonly record struct TeamDraft(OfficerState[] Members, OfficerState[] Candidates, int Seats = 0, int Future = 0);

internal sealed class TeamSelection(CorpsForces forces, TacticSelection selection)
{
    internal static TeamDraft Draft(OfficerState[] ordered, int future = 0)
    {
        if (ordered.Length < 2) return new([], []);
        // The caller uses the public commander order. Reserve the next leaders and one
        // resident, then share the remaining deputies across the actual columns.
        int spare = Math.Max(0, ordered.Length - future - 2);
        int seats = Math.Min(4, (spare + future) / (future + 1));
        return new([ordered[0]], seats == 0 ? [] : ordered[(1 + future)..], seats, future);
    }

    // Survey and final staffing must reserve the same seats for missing technologies.
    private (int Seats, int? Land, int? Ship) Requirements(TeamDraft draft, FormationRule land, FormationRule? ship)
    {
        int capacity = Math.Min(land.OfficerCapacity, ship?.OfficerCapacity ?? int.MaxValue);
        int? Missing(int? id) => id is int required && !selection.HasTactic(draft.Members, required) ? required : null;
        return (Math.Min(draft.Seats, capacity - draft.Members.Length),
            Missing(land.RequiredTacticId), Missing(ship?.RequiredTacticId));
    }

    internal bool CanStaff(TeamDraft draft, FormationRule land, FormationRule? ship)
    {
        var (seats, first, second) = Requirements(draft, land, ship);
        if (draft.Members.Length == 0 || seats < 0) return false;
        if (seats == 0) return first is null && second is null;
        if (seats == 1 && first is int a && second is int b)
            return draft.Candidates.Any(p => selection.Skills(p).ContainsKey(a) && selection.Skills(p).ContainsKey(b));
        return (first is null || selection.HasTactic(draft.Candidates, first.Value)) &&
            (second is null || selection.HasTactic(draft.Candidates, second.Value));
    }

    // Holding back a specialist only helps the next team by the gain over
    // the next substitute. With equivalent substitutes there is no reason to hold anyone back.
    private int LaterValue(OfficerState person, bool needSiege)
    {
        int power = 0;
        foreach (var t in selection.Tactics(person))
            if (person.Injury == 0 && t.Effect == TacticEffect.Martial && (!needSiege || t.AffectsFacilities))
            {
                // Price the strongest alternative with a favored middle-rank allocation.
                int chance = TacticMath.AllocationChance(BattleRank.Middle, 3, true, allocation: forces.Companion.TacticAllocation);
                long value = TacticMath.MartialPowerNumerator(t.Power, person.TacticProficiencies[t.Category!.Value]);
                power = Math.Max(power, (int)Int128.Min(100, (Int128)value * Math.Min(100, chance) *
                    (forces.Ability(person).War + 45L) / 2_500_000));
            }
        if (needSiege && forces.Rules.Formations.Values.Any(f => forces.IsSiege(f.Id) &&
            f.RequiredTacticId is int id && selection.Skills(person).ContainsKey(id))) power += 40;
        return power;
    }

    internal OfficerState[]? Crew(TeamDraft draft, FormationRule land, FormationRule? ship, Engagement mission)
    {
        var (seats, landTech, shipTech) = Requirements(draft, land, ship);
        if (draft.Members.Length == 0 || seats < 0) return null;
        if (seats == 0) return landTech is null && shipTech is null ? draft.Members : null;
        bool Provides(OfficerState person, int? id) => id is int required && selection.Skills(person).ContainsKey(required);

        var environment = mission.EnvironmentFor(forces.Rules, land, ship);
        var crew = new OfficerState[draft.Members.Length + seats];
        draft.Members.CopyTo(crew, 0);
        var pool = draft.Candidates;
        // Score every available specialist. Bound stack use even for a very large garrison.
        Span<(int Merit, int Effect)> fits = pool.Length <= 64
            ? stackalloc (int, int)[pool.Length] : new (int, int)[pool.Length];
        Span<int> later = pool.Length <= 64 ? stackalloc int[pool.Length] : new int[pool.Length];
        for (int i = 0; i < pool.Length; i++)
            later[i] = draft.Future > 0 ? LaterValue(pool[i], mission.Role == CombatRole.Escort) : 0;

        int covered = 0;
        foreach (var officer in draft.Members)
            covered |= selection.Options(officer, environment, mission, crew.Length).Preferred.Coverage;
        int changed = 0;
        for (int seat = draft.Members.Length; seat < crew.Length; seat++)
        {
            // A deputy already taken for a technology can no longer substitute on the next team.
            int best = 0, second = 0, scarce = -1;
            for (int i = 0; i < later.Length; i++)
                if (later[i] > best) (scarce, best, second) = (i, later[i], best);
                else second = Math.Max(second, later[i]);
            int pick = -1;
            (int Tech, int Fit) priority = default;
            for (int i = 0; i < pool.Length; i++)
            {
                // Only an officer whose previous first choice has just been covered
                // needs repricing. A second healer may have an excellent attack instead.
                if (seat == draft.Members.Length || (fits[i].Effect & changed) != 0)
                {
                    var person = pool[i];
                    var ability = forces.Ability(person);
                    var choice = selection.Options(person, environment, mission, crew.Length, covered).Preferred;
                    int affinity = PersonnelRulebook.AffinityDistance(person, crew[0]);
                    int merit = choice.Value + (mission.Field ? ability.War : ability.Leadership) / 5 - affinity / 4;
                    if (draft.Future > 0 && (choice.Coverage & covered) != 0) merit = Math.Min(merit, 0);
                    fits[i] = (merit, choice.Coverage);
                }
                if (fits[i].Merit == int.MinValue) continue;
                int tech = (Provides(pool[i], landTech) ? 1 : 0) + (Provides(pool[i], shipTech) ? 1 : 0);
                var candidate = (tech, fits[i].Merit - (i == scarce ? best - second : 0));
                if (pick >= 0 && candidate.CompareTo(priority) <= 0) continue;
                pick = i;
                priority = candidate;
            }
            if ((landTech.HasValue || shipTech.HasValue) && priority.Tech == 0) return null;
            var officer = crew[seat] = pool[pick];
            changed = fits[pick].Effect & ~covered;
            covered |= changed;
            fits[pick] = (int.MinValue, 0);
            later[pick] = 0;
            if (Provides(officer, landTech)) landTech = null;
            if (Provides(officer, shipTech)) shipTech = null;
        }
        return landTech is null && shipTech is null ? crew : null;
    }
}
