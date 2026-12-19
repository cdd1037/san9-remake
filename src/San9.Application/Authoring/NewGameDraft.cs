using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;

namespace San9.Application.Authoring;

public sealed class NewGameDraft(ScenarioInitialState source, TextCatalog text,
    IReadOnlyDictionary<string, string> portraits)
{
    public ScenarioInitialState Source { get; } = source;
    public TextCatalog Text { get; } = text;
    public NewGameSetup Setup { get; private set; } = NewGameSetup.Empty;
    public ImmutableArray<OfficerDefaults> Candidates { get; } = source.OfficerCatalog.Values
        .ExceptBy(source.Officers.Select(o => o.State.Id), p => p.Id).OrderBy(p => p.Id).ToImmutableArray();
    public ImmutableArray<int> PlayerForceIds { get; private set; } = [];
    public IEnumerable<OfficerDefaults> DeploymentCandidates => Candidates.Where(p =>
        !Setup.IsAssigned(p.Id) && NewGameComposer.CanAppear(p, Source.Year, Source.NaturalDeathsEnabled));
    // Source and the library snapshot are fixed for this visit. Startup edits publish
    // their validated projection together, so queries reuse the same result.
    private NewGameComposition? _composition;
    public NewGameComposition Composition => _composition ??= NewGameComposer.Compose(Source, Setup, PlayerForceIds);
    public ScenarioInitialState Compose() => Composition.Scenario;
    public NewGameDraft WithShuffle(OpeningShuffle shuffle)
    {
        var preview = new NewGameDraft(Source, Text, portraits) { PlayerForceIds = PlayerForceIds };
        preview.Change(Setup with { Shuffle = shuffle });
        return preview;
    }
    public StrategySnapshot Preview() => new ScenarioSessionDefinition(Compose() with { PlayerForceId = null }, []).CreatePreview();
    public ScenarioForceSelection Selection() => ScenarioForceSelection.Read(Compose(),
        Composition.Definitions.AddText(Text), Composition.Definitions.AddPortraits(portraits));

    public IReadOnlyList<int> RestoreOpeningChoices(NewGameDraft previous)
    {
        Change(Setup with { Shuffle = previous.Setup.Shuffle });
        var selected = previous.PlayerForceIds.ToHashSet();
        var baseForces = Source.Forces.Where(f => selected.Contains(f.Id) &&
            previous.Source.Forces.Any(old => old.Id == f.Id)).Select(f => f.Id).ToArray();
        SetPlayerForces(baseForces);

        var skipped = new List<int>();
        foreach (var force in previous.Setup.Forces)
        {
            try { SetForces(Setup.Forces.Add(force)); }
            catch (InvalidDataException) { skipped.Add(force.RulerId); }
        }

        var selectedFounders = previous.Composition.Definitions.Forces.Where(f => selected.Contains(f.Id))
            .Select(f => f.FounderId).ToHashSet();
        SetPlayerForces(baseForces.Concat(Composition.Definitions.Forces.Where(f => selectedFounders.Contains(f.FounderId))
            .Select(f => f.Id)));

        foreach (var placement in previous.Setup.Placements)
        {
            try { Deploy([placement.OfficerId], placement.CityId, placement.JoinForce); }
            catch (InvalidDataException) { skipped.Add(placement.OfficerId); }
        }
        if (previous.Setup.AppearanceIds.IsEmpty) return skipped;
        try { DeployRandomly(previous.Setup.AppearanceIds); }
        catch (InvalidDataException)
        {
            foreach (int id in previous.Setup.AppearanceIds)
            {
                try { DeployRandomly([id]); }
                catch (InvalidDataException) { skipped.Add(id); }
            }
        }
        return skipped;
    }

    public void SetPlayerForces(IEnumerable<int> forceIds)
    {
        var selected = forceIds.Distinct().Order().ToImmutableArray();
        if (PlayerForceIds.SequenceEqual(selected)) return;
        var activated = ScenarioSessionDefinition.ActivatePlayerForces(Source, selected);
        var available = activated.Settlements.Where(s => !s.IsDormant).Select(s => s.Id).ToHashSet();
        var next = Setup with { Placements = Setup.Placements.Where(p => available.Contains(p.CityId)).ToImmutableArray() };
        var composition = NewGameComposer.Compose(Source, next, selected);
        PlayerForceIds = selected;
        Setup = next;
        _composition = composition;
    }

    public void DeployRandomly(IEnumerable<int> people) =>
        Change(Setup with { AppearanceIds = Setup.AppearanceIds.Union(people).Order().ToImmutableArray() });

    public void Deploy(IEnumerable<int> people, int cityId, bool joinForce)
    {
        var ids = people.ToHashSet();
        if (ids.Any(id => Setup.Forces.Any(f => f.RulerId == id))) throw new InvalidDataException("君主不能重复部署。");
        Change(Setup with { AppearanceIds = Setup.AppearanceIds.RemoveRange(ids),
            Placements = Setup.Placements.Where(p => !ids.Contains(p.OfficerId))
            .Concat(ids.Order().Select(id => new OfficerPlacement(id, cityId, joinForce))).ToImmutableArray() });
    }

    public void CancelDeployment(IEnumerable<int> people)
    {
        var ids = people.ToHashSet();
        Change(Setup with { AppearanceIds = Setup.AppearanceIds.RemoveRange(ids),
            Placements = Setup.Placements.Where(p => !ids.Contains(p.OfficerId)).ToImmutableArray() });
    }

    public void SetForces(IEnumerable<CreatedForce> forces)
    {
        var next = forces.ToImmutableArray();
        var removedCities = Setup.Forces.ExceptBy(next.Select(f => (f.RulerId, f.CityId)), f => (f.RulerId, f.CityId))
            .Select(f => f.CityId).ToHashSet();
        Change(Setup with { Forces = next, AppearanceIds = Setup.AppearanceIds.RemoveRange(next.Select(f => f.RulerId)),
            Placements = Setup.Placements.Where(p => !next.Any(f => f.RulerId == p.OfficerId) &&
            !(p.JoinForce && removedCities.Contains(p.CityId))).ToImmutableArray() });
    }

    private void Change(NewGameSetup next)
    {
        var composition = NewGameComposer.Compose(Source, next, PlayerForceIds);
        Setup = next;
        _composition = composition;
    }
}
