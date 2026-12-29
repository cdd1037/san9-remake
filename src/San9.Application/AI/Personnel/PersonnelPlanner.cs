using System.Collections.Immutable;
using San9.Application.AI.Military;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Personnel;

/// <summary>One ordered personnel work. Candidate lists belong to the work, commands belong to Core.</summary>
internal sealed partial class PersonnelPlanner(SimulationEngine engine, ScenarioSessionDefinition definition, int corpsId,
    StrategicGeography geography, CommandContext context, AiRandom random,
    Func<GameCommand, bool> submit)
{
    private readonly ScenarioInitialState content = definition.Content;
    private readonly GovernanceRulebook governance = definition.Rules.Governance;
    private WorldSnapshot World => engine.Snapshot;
    // Reuse each projection while its immutable input collections remain unchanged.
    // Commands still refresh current records, abilities and task availability before the next candidate.
    private WorldSnapshot? _projectedWorld;
    private CorpsState _corps = null!;
    private ForceState _force = null!;
    private OfficerState? _ruler;
    private ImmutableDictionary<int, OfficerAbilities> _abilities = ImmutableDictionary<int, OfficerAbilities>.Empty;
    private ImmutableArray<OfficerState> _own = [];
    private ImmutableArray<SettlementState> _places = [];
    private HashSet<int> _placeIds = [];
    private HashSet<int> _cityIds = [];
    private HashSet<int> _busy = [];
    private void Refresh()
    {
        var world = World;
        if (ReferenceEquals(world, _projectedWorld)) return;
        var corps = world.Corps.Single(c => c.Id == corpsId);
        var force = world.Forces.Single(f => f.Id == corps.OwnerId);
        bool ownerChanged = _projectedWorld is null || _corps.OwnerId != corps.OwnerId;
        _corps = corps;
        _force = force;
        _ruler = world.Officers.FirstOrDefault(p => p.Id == force.LeaderId);
        _abilities = engine.GetAbilities(world);
        if (_projectedWorld is null || _projectedWorld.Officers != world.Officers || ownerChanged)
            _own = world.Officers.Where(p => !p.IsDormant && p.IsServing && p.OwnerId == corps.OwnerId).ToImmutableArray();
        if (_projectedWorld is null || _projectedWorld.Settlements != world.Settlements ||
            _projectedWorld.Corps != world.Corps)
        {
            _places = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && BelongsToCorps(s, corps) &&
                s.CanHostPersons && s.Durability > 0 && s.Facility?.BuilderUnitId is null).ToImmutableArray();
            _placeIds = _places.Select(s => s.Id).ToHashSet();
            _cityIds = _places.Where(s => s.Kind == SettlementKind.City).Select(s => s.Id).ToHashSet();
        }
        if (_projectedWorld is null || _projectedWorld.Simulation.Tasks != world.Simulation.Tasks)
            _busy = world.Simulation.Tasks.Select(t => t.OfficerId).ToHashSet();
        _projectedWorld = world;
    }
    private static bool BelongsToCorps(SettlementState place, CorpsState corps) => place.OwnerId == corps.OwnerId &&
        corps.Includes(place.CorpsId);
    private CorpsState Corps { get { Refresh(); return _corps; } }
    private int Owner => Corps.OwnerId;
    private ForceState Force { get { Refresh(); return _force; } }
    private OfficerState? Ruler { get { Refresh(); return _ruler; } }
    private OfficerAbilities Ability(OfficerState p) { Refresh(); return _abilities[p.Id]; }
    private ImmutableArray<OfficerState> Own { get { Refresh(); return _own; } }
    private ImmutableArray<SettlementState> Places { get { Refresh(); return _places; } }
    private CampaignCommitments commitments;
    private bool Available(OfficerState p)
    {
        Refresh();
        return p.IsServing && p.OwnerId == _corps.OwnerId && !p.Acted && p.UnitId is null &&
            p.SettlementId is int home && _placeIds.Contains(home) && !_busy.Contains(p.Id) && commitments.Free(p);
    }
    private IEnumerable<OfficerState> Actors(int politics, bool byCity = false)
    {
        var eligible = Own.Where(p => Available(p) && _cityIds.Contains(p.SettlementId!.Value) &&
            engine.CanStartSettlementWork(p.SettlementId.Value) && Ability(p).Politics >= politics);
        if (!byCity) return eligible.OrderByDescending(p => Ability(p).Politics);
        var officers = eligible.ToLookup(p => p.SettlementId!.Value);
        return Places.SelectMany(city => officers[city.Id]);
    }
    private T Command<T>(Func<Guid, int, long, T> create) where T : GameCommand
    {
        long sequence = World.Simulation.NextSequence;
        return create(SimulationIdentity.Command(sequence, Owner), Owner, sequence);
    }
    private bool Legal(GameCommand command) => engine.GetPreparationEligibility(context, command) == CommandRejection.None;
    private int Relation(int? other) => other is int id && World.Forces.Any(f => f.Id == id && !f.IsEliminated)
        ? World.Relations.FirstOrDefault(r => r.FirstId == Math.Min(id, Owner) && r.SecondId == Math.Max(id, Owner))?.Value ?? 100 : 100;
    private int Threshold(OfficerState target) => Ruler is { } ruler ? engine.GetRecruitmentThreshold(ruler.Id, target.Id) : 0;

    internal static bool Handles(AiWork work) => work is AiWork.Adviser or AiWork.Offices or
        AiWork.Reward or AiWork.GrantTreasure or AiWork.ConfiscateTreasure or
        AiWork.MoveOfficers or AiWork.Search or AiWork.RecruitLocal or AiWork.RecruitEnemy;

    internal AiWorkReport Run(AiWork work, int limit, AiState state,
        IReadOnlyDictionary<int, long> quotas, MilitaryPlanner? military = null, IReadOnlySet<int>? emptied = null)
    {
        commitments = new(state.Campaigns, corpsId);
        int used = 0, submitted = 0, rejected = 0, empty = 0;
        AiWorkReport Report(AiWorkEnd end) =>
            new(corpsId, work, end, used, submitted) { Rejected = rejected, EmptyPlans = empty };
        bool Send(GameCommand command)
        {
            used++;
            if (submit(command)) { submitted++; return true; }
            rejected++;
            return false;
        }
        switch (work)
        {
            case AiWork.Adviser:
                if (Adviser() is { } adviser) Send(adviser);
                break;
            case AiWork.Offices:
                if (Offices(state) is { } assignment) Send(assignment);
                break;
            case AiWork.Reward:
                foreach (var reward in Rewards()) Send(reward);
                break;
            case AiWork.GrantTreasure:
                if (GrantTreasure() is not { } grant) return Report(AiWorkEnd.PreparationFailed);
                Send(grant);
                break;
            case AiWork.ConfiscateTreasure:
                if (ConfiscateTreasure() is { } confiscation) Send(confiscation);
                break;
            case AiWork.MoveOfficers:
                MoveOfficers(limit, quotas, new(corpsId, state.Campaigns, military?.Defenses),
                    military?.StaffingIntel(), emptied, move =>
                {
                    if (move is null) { used++; empty++; return false; }
                    return Send(move);
                });
                break;
            case AiWork.Search:
                return Search(limit);
            case AiWork.RecruitLocal:
            case AiWork.RecruitEnemy:
                var strategy = state.Corps.Single(c => c.CorpsId == corpsId);
                var actors = (work == AiWork.RecruitEnemy ? Actors(45, byCity: true) : Actors(35)).Select(p => p.Id).ToList();
                bool hasGroup = false, triedPairing = false;
                foreach (var targets in RecruitTargets(work, strategy))
                {
                    hasGroup = true;
                    if (targets.Count == 0) continue;
                    if (actors.Count == 0) return Report(AiWorkEnd.NoActors);
                    triedPairing = true;
                    while (used < limit && targets.Count > 0 && actors.Count > 0 &&
                        RecruitPair(actors, targets) is { } chosen)
                    {
                        actors.Remove(chosen.Actor);
                        targets.Remove(chosen.Target);
                        Send(Command((id, f, seq) => new RecruitOfficersCommand(id, f, seq, [chosen.Actor], chosen.Target)));
                    }
                    if (used == 0) continue;
                    if (used < limit && (actors.Count == 0 || targets.Count == 0)) return Report(AiWorkEnd.Completed);
                    break;
                }
                if (!hasGroup) return Report(strategy.Source is null ? AiWorkEnd.NoOpponent : AiWorkEnd.IneligibleOpponent);
                if (!triedPairing) return Report(AiWorkEnd.NoCandidates);
                // No further pair is possible without a state change. Charge the remaining budget once.
                empty = limit - used;
                used = limit;
                return Report(AiWorkEnd.AttemptsExhausted);
        }
        return Report(used >= limit && work != AiWork.Reward ? AiWorkEnd.AttemptsExhausted : AiWorkEnd.Completed);
    }

    private IEnumerable<List<int>> RecruitTargets(AiWork work, AiCorpsState strategy)
    {
        var visible = World.Officers.Where(p => !p.IsDormant && p.IsVisible);
        if (work == AiWork.RecruitLocal)
        {
            yield return visible.Where(p => p.Status == OfficerStatus.Free || Detained(p))
                .OrderByDescending(p => Maximum(Ability(p))).Select(p => p.Id).ToList();
            yield break;
        }
        int owner = Owner;
        var dispatched = World.Simulation.Tasks.Where(t => t.ForceId == owner && t.Kind == "personnel-recruit")
            .Select(t => t.Journey?.TargetOfficerId).ToHashSet();
        var byOwner = visible.Where(p => p.Loyalty <= 90 && !dispatched.Contains(p.Id) &&
            p.Status is OfficerStatus.Governor or OfficerStatus.Strategist or OfficerStatus.Serving).ToLookup(p => p.OwnerId);
        foreach (int opponent in StrategyPlanner.MissionOpponents(World, Corps, strategy, geography, requireBorder: true))
            yield return byOwner[opponent].OrderBy(p => p.Loyalty).Select(p => p.Id).ToList();
    }

    private (int Actor, int Target)? RecruitPair(List<int> actors, List<int> targets)
    {
        foreach (int target in targets)
        {
            var feasible = actors.Select(actor =>
            {
                var preview = engine.GetPersonnelJourney(Owner, actor, target, PersonnelJourneyKind.Recruit);
                int threshold = preview.Available ? preview.RecruitmentThreshold!.Value : 0;
                int score = !preview.Available ? 0 : preview.Advice.Opinion switch
                    { AdviserOpinion.Favorable => 100, AdviserOpinion.Unfavorable => 0, _ => threshold };
                return (Actor: actor, Score: score, Threshold: threshold);
            }).Where(p => p.Score >= 20);
            var selected = feasible.OrderByDescending(p => p.Threshold).FirstOrDefault();
            if (selected.Score < 20) continue;
            return (selected.Actor, target);
        }
        return null;
    }

    internal static int Maximum(OfficerAbilities a) => Math.Max(Math.Max(a.War, a.Intelligence), Math.Max(a.Politics, a.Leadership));
    private static long Sum(OfficerAbilities a) => (long)a.War + a.Intelligence + a.Politics + a.Leadership;

    private bool DetainedAtPost(OfficerState p) => p.Status == OfficerStatus.Captive &&
        AppointmentRules.DetainedAtPost(p, Owner, World.Settlements.FirstOrDefault(s => s.Id == p.SettlementId));

    private bool Detained(OfficerState p) => DetainedAtPost(p) || p.Status == OfficerStatus.Captive &&
        p.UnitId is int unit && World.Units.Any(u => u.Id == unit && u.OwnerId == Owner);

    internal static PrisonerDisposition Disposition(int threshold, int relation, int affinity, OfficerAbilities abilities) =>
        threshold < 1 && relation >= 60 ? PrisonerDisposition.Release :
        threshold < 1 && relation <= 39 && Maximum(abilities) <= 89 && affinity > 40 || threshold >= 1 && relation < 10
            ? PrisonerDisposition.Execute : PrisonerDisposition.Retain;

    internal PrisonerProgress PreparePrisoners()
    {
        var execute = new List<int>();
        var release = new List<int>();
        foreach (var p in World.Officers.Where(p => !p.IsDormant && DetainedAtPost(p)).OrderBy(p => Sum(Ability(p))))
        {
            var disposition = Disposition(Threshold(p), Relation(p.OwnerId), Ruler is { } ruler ? PersonnelRulebook.AffinityDistance(p, ruler) : 0, Ability(p));
            if (disposition == PrisonerDisposition.Execute &&
                !PrisonerExecutionRules.IsProhibited(engine.Companion, World.Simulation, Owner,
                    World.Forces.Any(f => f.Id == p.OwnerId && f.LeaderId == p.Id))) execute.Add(p.Id);
            if (disposition == PrisonerDisposition.Release) release.Add(p.Id);
        }
        return new(execute.ToImmutableArray(), release.ToImmutableArray(), 0, 0, 0);
    }

    internal PrisonerProgress Dispose(PrisonerProgress progress, int limit)
    {
        bool emptyProduction = false;
        while (progress.Attempts < limit && (!progress.Execute.IsEmpty || !progress.Release.IsEmpty))
        {
            emptyProduction = true;
            bool execute = !progress.Execute.IsEmpty;
            int person = execute ? progress.Execute[0] : progress.Release[0];
            progress = execute ? progress with { Execute = progress.Execute.RemoveAt(0) } : progress with { Release = progress.Release.RemoveAt(0) };
            var prisoner = World.Officers.Single(p => p.Id == person);
            if (!DetainedAtPost(prisoner)) continue;
            int chance = execute ? Math.Max(0, 40 - Relation(prisoner.OwnerId)) : 50;
            if (execute && !World.Simulation.Controls.Any(c => c.ForceId == prisoner.OwnerId && c.Kind == ControllerKind.Player)) chance /= 10;
            if (!random.Percent(chance)) continue;
            bool accepted = submit(Command<GameCommand>((id, f, seq) => execute ? new ExecutePrisonerCommand(id, f, seq, person) : new ExileOfficerCommand(id, f, seq, person)));
            progress = progress with { Attempts = progress.Attempts + 1, Submitted = progress.Submitted + (accepted ? 1 : 0), Rejected = progress.Rejected + (accepted ? 0 : 1) };
            emptyProduction = false;
            if (World.Simulation.Boundary != SimulationBoundary.Stable) break;
        }
        if (emptyProduction) progress = progress with { Attempts = progress.Attempts + 1, EmptyPlans = progress.EmptyPlans + 1 };
        return progress;
    }
}

internal enum PrisonerDisposition { Retain, Execute, Release }
internal sealed record PrisonerProgress(ImmutableArray<int> Execute, ImmutableArray<int> Release, int Attempts, int Submitted, int Rejected)
{
    internal int EmptyPlans { get; init; }
}
