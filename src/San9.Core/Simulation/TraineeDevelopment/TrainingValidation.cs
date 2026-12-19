using System.Collections.Immutable;
using San9.Core.Domain;
using static San9.Core.Simulation.TrainingStats;

namespace San9.Core.Simulation;

internal sealed partial class TraineeDevelopment
{
    internal static void ValidateContent(SimulationState sim, TraineeRules? rules)
    {
        if (sim.Trainees.IsEmpty && sim.Graduates.IsEmpty) return;
        if (rules is null) throw new ArgumentException("Missing training catalog.");
        var catalog = rules.Catalog;
        bool Known(TraineeIdentity id) =>
            catalog.Portraits.Any(p => p.Key == id.PortraitKey) &&
            catalog.Surnames.Any(s => s.Name == id.Surname && s.FlagGlyph == id.FlagGlyph) &&
            (id.Female ? catalog.FemaleNames : catalog.MaleNames).Contains(id.GivenName);
        if (sim.Trainees.Values.Any(t => !Known(t.Identity) || !t.LearnedTactics.IsSubsetOf(catalog.Curriculum)) ||
            sim.Graduates.Values.Any(g => !Known(g.Identity)))
            throw new ArgumentException("Unknown training identity or tactic.");
    }

    internal static void Validate(WorldMutation world)
    {
        var sim = world.Simulation;
        if (sim.Trainees is null || sim.Graduates is null)
            throw new ArgumentException("Invalid training collections.");
        if (sim.Trainees.IsEmpty && sim.Graduates.IsEmpty && sim.PendingTraining is null) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        bool Identity(TraineeIdentity id) => id is not null && !string.IsNullOrWhiteSpace(id.Surname) &&
            !string.IsNullOrWhiteSpace(id.GivenName) && !string.IsNullOrWhiteSpace(id.PortraitKey) &&
            id.FlagGlyph >= -1 && id.BirthYear != 0 && GameYear.InclusiveYears(id.BirthYear, world.Clock.Year) > 0 &&
            names.Add(id.Name);
        static bool Stats(OfficerAbilities start, OfficerAbilities end) => Enumerable.Range(0, 4)
            .All(i => Get(start, i) > 0 && Get(end, i) >= Get(start, i) && Get(end, i) <= 100);
        static bool Proficiency(ImmutableArray<int> values) => !values.IsDefault && values.Length == 9 &&
            values.All(p => p is >= 0 and <= 1000);
        static bool History(ImmutableArray<int> values) => !values.IsDefault && values.Length <= 3 &&
            values.All(i => i is >= 1 and <= 14) && values.Distinct().Count() == values.Length;
        foreach (var (force, t) in sim.Trainees)
        {
            if (t is null || t.ForceId != force || !world.Forces.TryGetValue(force, out var owner) || owner.IsEliminated ||
                !sim.Controls.Any(c => c.ForceId == force && c.Kind == ControllerKind.Player) ||
                !Identity(t.Identity) || !world.AllOfficers.ContainsKey(t.DiscovererId) || !Enum.IsDefined(t.Stage) ||
                t.SubstituteIntroducerId is int substitute && !world.AllOfficers.ContainsKey(substitute) ||
                !Enum.IsDefined(t.Policy) || t.Trigger is < 1 or > 15 || t.Personality is < 0 or > 3 ||
                t.Righteousness is < 0 or > 15 || t.Ambition is < 0 or > 15 || t.Affinity is < 0 or >= 150 ||
                t.LifespanTier is < 2 or > 7 || t.Injury is < 0 or > 7 || t.Remaining is < 0 or > 9 ||
                t.Evaluation is < 0 or > 4 || !Stats(t.Initial, t.Abilities) || !Stats(t.Abilities, t.Caps) ||
                !Proficiency(t.Proficiencies) || !History(t.History) || t.Extended != t.History.Contains(5) ||
                t.LearnedTactics is null || t.LearnedTactics.Any(i => i < 0) || t.MasteredCategories.IsDefault ||
                t.MasteredCategories.Any(i => i is < 0 or > 8) || !t.MasteredCategories.SequenceEqual(t.MasteredCategories.Distinct().Order()) ||
                t.MidpointPractice is { } practice && (t.Remaining is not (5 or 6) || t.Extended ||
                    practice.Category is < 0 or > 8 || practice.Gain < 0 || !Enum.IsDefined(practice.Policy)) ||
                t.Away && (t.Stage != TraineeStage.Training || t.Remaining is not (8 or 5 or 2) ||
                    t.History.LastOrDefault() is not (9 or 11 or 12)) ||
                t.Stage == TraineeStage.AwaitingPlacement && t.Remaining != 0 ||
                t.Stage == TraineeStage.Waiting && (t.MentorId is not null || t.Remaining != 0 || !t.History.IsEmpty ||
                    t.Abilities != t.Initial || t.Injury != 0 || t.Evaluation != 0) ||
                t.Stage != TraineeStage.Waiting && (t.MentorId is not int mentor || !world.AllOfficers.ContainsKey(mentor)))
                throw new ArgumentException("Invalid trainee state.");
        }

        foreach (var (id, g) in sim.Graduates)
        {
            if (g is null || !Identity(g.Identity) || !world.AllForces.ContainsKey(g.ForceId) ||
                !world.AllOfficers.TryGetValue(id, out var person) || person.IsDormant || person.BirthYear != g.Identity.BirthYear ||
                person.IsFemale != g.Identity.Female || person.Surname != g.Identity.Surname || person.AppearanceYear != g.Date.Year ||
                !world.AllOfficers.ContainsKey(g.DiscovererId) || !world.AllOfficers.ContainsKey(g.MentorId) ||
                !world.AllOfficers.ContainsKey(g.RulerId) || g.RulerId == id ||
                g.DiscovererId == id || g.MentorId == id || !Enum.IsDefined(g.Policy) || !g.Date.IsXunBoundary ||
                g.Date.Year == 0 || g.Date.DayNumber < sim.Started.DayNumber || g.Date.DayNumber > world.Clock.DayNumber ||
                !Stats(g.Initial, g.Final) || !Proficiency(g.Proficiencies) || !History(g.History))
                throw new ArgumentException("Invalid graduate history.");
        }

        if (sim.PendingTraining is not { } pending) return;
        if (sim.ActiveControl >= sim.Controls.Length || sim.Controls[sim.ActiveControl].ForceId != pending.ForceId ||
            !sim.Trainees.TryGetValue(pending.ForceId, out var student) || student.Away ||
            student.Stage == TraineeStage.AwaitingPlacement || pending.RollIndex < 0 ||
            !Enum.IsDefined(pending.Choice) || pending.Options.IsDefaultOrEmpty ||
            pending.Options.Distinct().Count() != pending.Options.Length || pending.ChangingEvent is not (null or 6 or 8))
            throw new ArgumentException("Invalid training continuation.");
        bool Eligible(int id) => world.Officers.TryGetValue(id, out var o) && o.IsServing && o.OwnerId == student.ForceId &&
            (pending.ChangingEvent is null || id != student.MentorId && id != world.Forces[student.ForceId].LeaderId);
        bool valid = pending.Choice switch
        {
            TrainingChoice.Mentor => pending.Options.All(Eligible) && pending.SelectedMentor is null && pending.Fallback is null,
            TrainingChoice.Policy => pending.Options.SequenceEqual([0, 1, 2]) && pending.SelectedMentor is int id &&
                Eligible(id) && pending.Fallback is null,
            TrainingChoice.Lesson => pending.Options.Length is 3 or 4 &&
                pending.Options.All(i => i is >= 0 and <= TrainingLessons.DelegateToMentor) &&
                pending.Fallback is int fallback && fallback != TrainingLessons.DelegateToMentor && pending.Options.Contains(fallback) &&
                pending.SelectedMentor is null && pending.ChangingEvent is null && student.MentorId is int mentor && Eligible(mentor),
            _ => false
        };
        if (!valid) throw new ArgumentException("Invalid training choices.");
    }
}
