using San9.Content.Authoring;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public enum OpeningRestriction { None, NoCandidates, Age, NoVacantCity, AlreadyDeployed, AppearanceAge }

public readonly record struct OpeningAvailability(OpeningRestriction Create, OpeningRestriction Random,
    int ManualCount, int CreatedCount, int CancelCount, int EligibleCount)
{
    public int AssignedCount => CreatedCount + CancelCount;
    public int RandomCount => EligibleCount - AssignedCount;
    public bool OnlyRandomRemaining => ManualCount == 0 && RandomCount > 0;

    public static OpeningAvailability From(OpeningRoster roster) =>
        Evaluate(roster.Candidates, roster.Year, roster.NaturalDeathsEnabled, roster.Settlements, NewGameSetup.Empty);

    public static OpeningAvailability From(NewGameDraft draft) =>
        Evaluate(draft.Candidates, draft.Source.Year, draft.Source.NaturalDeathsEnabled,
            draft.Source.Settlements.Select(s => new OpeningSettlement(s.Kind, s.OwnerId, s.IsDormant, s.CanHostPersons)), draft.Setup);

    private static OpeningAvailability Evaluate(IReadOnlyCollection<OfficerDefaults> candidates, int year, bool naturalDeaths,
        IEnumerable<OpeningSettlement> settlements, NewGameSetup setup)
    {
        var eligible = candidates.Where(p => NewGameComposer.CanDeploy(p, year, naturalDeaths));
        int manualCount = eligible.Count(p => !setup.IsAssigned(p.Id));
        var create = candidates.Count == 0 ? OpeningRestriction.NoCandidates :
            !eligible.Any() ? OpeningRestriction.Age : OpeningRestriction.None;
        if (!setup.Forces.IsEmpty) create = OpeningRestriction.None;
        else if (create == OpeningRestriction.None && !settlements.Any(s =>
            s.Kind == SettlementKind.City && s.OwnerId is null && !s.IsDormant && s.CanHostPersons))
            create = OpeningRestriction.NoVacantCity;
        int total = candidates.Count(p => NewGameComposer.CanAppear(p, year, naturalDeaths));
        // The validated draft keeps rulers, city placements and random appearances disjoint.
        int assigned = setup.Forces.Length + setup.DeploymentCount;
        var random = candidates.Count == 0 ? OpeningRestriction.NoCandidates :
            total == 0 ? OpeningRestriction.AppearanceAge :
            assigned < total ? OpeningRestriction.None : OpeningRestriction.AlreadyDeployed;
        return new(create, random, manualCount, setup.Forces.Length, setup.DeploymentCount, total);
    }
}
