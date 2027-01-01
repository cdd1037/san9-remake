using System.Collections.Immutable;
using San9.Core.Domain;
using static San9.Core.Simulation.TrainingStats;

namespace San9.Core.Simulation;

internal static class TraineeGeneration
{
    internal static TraineeState? Generate(WorldMutation world, TraineeRules rules, int force, OfficerState ruler,
        OfficerState discoverer, int trigger)
    {
        var identity = Identity(world, rules, force);
        if (identity is null) return null;
        var rolls = new TrainingRolls(world);
        OfficerAbilities caps = default;
        for (int i = 0; i < 4; i++)
        {
            int reference = Get(discoverer.BaseAbilities, i);
            int start = (i < 2 ? 35 : 30) + rolls.Draw((reference - 50) / 3 + (i < 2 ? 20 : 25));
            int limit = Math.Min(100, world.OfficerGrowth.MaximumBaseAbility);
            rolls.Abilities = Set(rolls.Abilities, i, Math.Min(start, limit));
            int cap = Math.Min(limit, 70 + Math.Max(0, (reference - 74) / 6) + rolls.Draw(30));
            caps = Set(caps, i, Math.Max(cap, Get(rolls.Abilities, i)));
        }

        var stats = rolls.Abilities;
        var tactics = InitialTactics(rules, discoverer, trigger, rolls);
        var proficiencies = new int[9];
        var mastery = new SortedSet<int>();
        foreach (var tactic in rules.Lessons.Where(t => tactics.Contains(t.Id)))
        {
            int category = tactic.Category!.Value;
            proficiencies[category] = Math.Min(Math.Min(1000, world.OfficerGrowth.TacticProficiencyCap),
                proficiencies[category] + tactic.TrainingRequirement / 3 + rolls.Draw(50));
            mastery.Add(category);
        }
        int martial = Math.Min(5, (stats.Leadership + stats.War - 100) / 20 + 2);
        int strategy = Math.Min(3, (stats.Intelligence + stats.Politics - 80) / 20);
        for (int i = 0; i < martial; i++) mastery.Add(rolls.Draw(6));
        for (int i = 0; i < strategy; i++) mastery.Add(6 + rolls.Draw(3));

        int Trait(int reference) => rolls.Chance(50) ? Math.Clamp(reference + 2 - rolls.Draw(5), 0, 15) : rolls.Draw(16);
        return new()
        {
            ForceId = force, DiscovererId = discoverer.Id, Trigger = trigger, Identity = identity,
            Abilities = stats, Initial = stats, Caps = caps, LearnedTactics = tactics,
            Proficiencies = [.. proficiencies], MasteredCategories = [.. mastery],
            Affinity = rolls.Chance(80) ? (ruler.Affinity + 160 - rolls.Draw(21)) % 150 : rolls.Draw(150),
            Righteousness = Trait(discoverer.Righteousness), Ambition = Trait(discoverer.Ambition),
            Personality = rolls.Chance(50) ? discoverer.Personality : rolls.Draw(4),
            LifespanTier = 2 + rolls.Draw(6)
        };
    }

    internal static ImmutableSortedSet<int> InitialTactics(TraineeRules rules, OfficerState discoverer,
        int trigger, TrainingRolls rolls)
    {
        var known = ImmutableSortedSet.CreateBuilder<int>();
        if (trigger == 2 && rolls.Chance(30)) known.Add(rules.Lessons[19].Id);
        if (trigger is >= 4 and <= 15)
        {
            int index = trigger - 4;
            int ability = rolls.Abilities.Leadership + rolls.Abilities.Intelligence;
            int rank = Math.Min(index % 3, ability >= 120 ? 2 : ability >= 110 ? 1 : 0);
            for (int j = 0; j <= rank; j++) known.Add(rules.Lessons[index / 3 * 3 + j].Id);
        }
        for (int i = 0; i < rules.Lessons.Length; i++)
        {
            int id = rules.Lessons[i].Id;
            if (!BasicLesson(i) || known.Contains(id)) continue;
            if (rolls.Chance(discoverer.LearnedTactics.Contains(id) ? Math.Min(50, rolls.Abilities.Intelligence) : 10))
                known.Add(id);
        }
        return known.ToImmutable();
    }

    // The original fifty portraits supplied the bracket weights. Age no longer depends on the image.
    internal static (int Minimum, int Count) AgeBracket(int percentile) => percentile switch
    {
        < 14 => (15, 3),
        < 32 => (18, 3),
        < 64 => (21, 4),
        < 92 => (25, 5),
        _ => (30, 3)
    };

    private static TraineeIdentity? Identity(WorldMutation world, TraineeRules rules, int force)
    {
        var catalog = rules.Catalog;
        var used = world.Simulation.Graduates.Values.Select(g => g.Identity)
            .Concat(world.Simulation.Trainees.Values.Where(t => t.ForceId != force).Select(t => t.Identity)).ToArray();
        var taken = used.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var officer in world.Officers.Values)
            if (!world.Simulation.Graduates.ContainsKey(officer.Id) && rules.OfficerNames.TryGetValue(officer.Id, out var fullName))
                taken.Add(fullName);

        // Preserve the weight of duplicate given names, even when only a few legal combinations remain.
        var occupied = used.Select(i => i.Surname).ToHashSet(StringComparer.Ordinal);
        var portraits = world.Simulation.Trainees.Values.Select(t => t.Identity.PortraitKey)
            .Concat(world.Simulation.Graduates.Values.Select(g => g.Identity.PortraitKey)).ToHashSet(StringComparer.Ordinal);
        foreach (int id in world.AllOfficers.Keys)
            if (rules.OfficerPortraits.TryGetValue(id, out var key)) portraits.Add(key);
        int Pick(int count) => TrainingRolls.Running(world, "training-identity", count);
        TraineeSurname[] Families(ImmutableArray<string> names)
        {
            var available = catalog.Surnames.Where(f => names.Any(n => !taken.Contains(f.Name + n))).ToArray();
            var preferred = available.Where(f => !occupied.Contains(f.Name)).ToArray();
            return preferred.Length > 0 ? preferred : available;
        }

        var male = Families(catalog.MaleNames);
        var female = Families(catalog.FemaleNames);
        int percent = world.Companion.TraineeFemalePercent;
        var faces = catalog.Portraits.Where(f => !portraits.Contains(f.Key) &&
            (f.Gender == PortraitGender.Male && male.Length > 0 && percent != 100 ||
             f.Gender == PortraitGender.Female && female.Length > 0 && percent != 0)).ToArray();
        if (faces.Length == 0) return null;
        if (percent is > 0 and < 100 && faces.Any(f => f.Gender != faces[0].Gender))
        {
            var gender = Pick(100) < percent ? PortraitGender.Female : PortraitGender.Male;
            faces = faces.Where(f => f.Gender == gender).ToArray();
        }
        var face = faces[Pick(faces.Length)];
        bool isFemale = face.Gender == PortraitGender.Female;
        var (minimum, count) = AgeBracket(Pick(100));
        int age = minimum + Pick(count);
        var names = isFemale ? catalog.FemaleNames : catalog.MaleNames;
        var families = isFemale ? female : male;
        // Each surname has one slot per given-name row. Reject as many slots as there are conflicts,
        // then choose uniformly among its legal rows. This preserves the joint weight of both draws.
        int slot = Pick(checked(families.Length * names.Length));
        var family = families[slot % families.Length];
        var legal = names.Where(n => !taken.Contains(family.Name + n)).ToArray();
        string given;
        if (slot / families.Length < names.Length - legal.Length)
        {
            // A single bounded redraw replaces repeated rejection when a small catalog is almost exhausted.
            var pairs = (from f in families from n in names where !taken.Contains(f.Name + n) select (f, n)).ToArray();
            (family, given) = pairs[Pick(pairs.Length)];
        }
        else given = legal[Pick(legal.Length)];
        return new(family.Name, given, face.Key, family.FlagGlyph, isFemale,
            checked((int)GameYear.Add(world.Clock.Year, 1 - age)));
    }
}
