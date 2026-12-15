using San9.Content.Authoring;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public enum OpeningRestriction { None, NoCandidates, Age, NoVacantCity, AlreadyDeployed }

public readonly record struct OpeningAvailability(OpeningRestriction Create, OpeningRestriction Deploy)
{
    public static OpeningAvailability From(OpeningRoster roster) =>
        Evaluate(roster.Candidates, roster.Year, roster.NaturalDeathsEnabled, roster.Settlements, NewGameSetup.Empty);

    public static OpeningAvailability From(NewGameDraft draft) =>
        Evaluate(draft.Candidates, draft.Source.Year, draft.Source.NaturalDeathsEnabled,
            draft.Source.Settlements.Select(s => new OpeningSettlement(s.Kind, s.OwnerId, s.IsDormant, s.CanHostPersons)), draft.Setup);

    private static OpeningAvailability Evaluate(IReadOnlyCollection<OfficerDefaults> candidates, int year, bool naturalDeaths,
        IEnumerable<OpeningSettlement> settlements, NewGameSetup setup)
    {
        var eligible = candidates.Where(p => NewGameComposer.CanDeploy(p, year, naturalDeaths));
        var restriction = candidates.Count == 0 ? OpeningRestriction.NoCandidates :
            !eligible.Any() ? OpeningRestriction.Age : OpeningRestriction.None;
        var create = restriction;
        if (!setup.Forces.IsEmpty) create = OpeningRestriction.None;
        else if (create == OpeningRestriction.None && !settlements.Any(s =>
            s.Kind == SettlementKind.City && s.OwnerId is null && !s.IsDormant && s.CanHostPersons))
            create = OpeningRestriction.NoVacantCity;
        var deploy = restriction;
        if (deploy == OpeningRestriction.None && !eligible.Any(p => !setup.Forces.Any(f => f.RulerId == p.Id) &&
            !setup.Placements.Any(a => a.OfficerId == p.Id)))
            deploy = OpeningRestriction.AlreadyDeployed;
        return new(create, deploy);
    }
}
