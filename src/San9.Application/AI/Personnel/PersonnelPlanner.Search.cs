using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

internal sealed partial class PersonnelPlanner
{
    private const int MaximumSearchJourneyDays = 255;

    private AiWorkReport Search(int limit)
    {
        int used = 0, submitted = 0, rejected = 0, empty = 0;
        if (!World.Officers.Any(p => !p.IsDormant && p.Status == OfficerStatus.Undiscovered))
            return new(corpsId, AiWork.Search, AiWorkEnd.NoCandidates, 0, 0);
        var corps = Corps;
        var settlements = World.Settlements.Where(s => !s.IsDestroyed).ToDictionary(s => s.Id);
        var residents = Staffing.ResidentCounts(World, settlements);
        // Only the adviser sees local discoveries. Unbuilt places belong to their governing city.
        var targets = engine.GetSearchPlaces(Owner).Where(id =>
        {
            if (settlements.TryGetValue(id, out var built)) return BelongsToCorps(built, corps) && residents.ContainsKey(id);
            return content.RegionCityIds.TryGetValue(id, out int cityId) &&
                settlements.TryGetValue(cityId, out var city) && !city.IsDormant && BelongsToCorps(city, corps);
        }).ToList();
        if (targets.Count == 0) return new(corpsId, AiWork.Search, AiWorkEnd.NoCandidates, 0, 0);
        var actors = Actors(45).Select(p => p.Id).Where(actor => targets.Any(target =>
            engine.GetPersonnelJourney(Owner, actor, target, PersonnelJourneyKind.Search, includeAdvice: false)
                .DistanceDays is >= 0 and <= MaximumSearchJourneyDays)).ToList();
        if (actors.Count == 0) return new(corpsId, AiWork.Search, AiWorkEnd.NoActors, 0, 0);
        while (used < limit && targets.Count > 0 && actors.Count > 0 && World.Simulation.Boundary == SimulationBoundary.Stable)
        {
            (int Actor, int Target)? pair = null;
            foreach (int target in targets)
            {
                foreach (int actor in actors)
                {
                    var preview = engine.GetPersonnelJourney(Owner, actor, target, PersonnelJourneyKind.Search);
                    if (!preview.Available || preview.DistanceDays is not (>= 0 and <= MaximumSearchJourneyDays) ||
                        preview.Advice.Opinion == AdviserOpinion.Unfavorable) continue;
                    pair = (actor, target);
                    break;
                }
                if (pair is not null) break;
            }
            if (pair is not { } chosen)
            {
                empty += limit - used;
                used = limit;
                break;
            }
            actors.Remove(chosen.Actor);
            targets.Remove(chosen.Target);
            used++;
            if (submit(Command((id, force, sequence) => new SearchCommand(id, force, sequence, [chosen.Actor], chosen.Target)))) submitted++;
            else rejected++;
        }
        return new(corpsId, AiWork.Search,
            used >= limit ? AiWorkEnd.AttemptsExhausted : AiWorkEnd.Completed, used, submitted)
            { Rejected = rejected, EmptyPlans = empty };
    }
}
