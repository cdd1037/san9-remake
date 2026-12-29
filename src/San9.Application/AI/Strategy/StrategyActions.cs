using System.Collections.Immutable;
using San9.Application.AI.Domestic;
using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Strategy;

/// <summary>Ordered strategy and diplomacy work; candidates are local, effects use public commands.</summary>
internal sealed partial class StrategyActions(SimulationEngine engine, ScenarioInitialState content,
    MilitaryRulebook? military, GovernanceRulebook governance, int corpsId, CommandContext context, AiRandom random,
    TerrainRoutes terrainRoutes, Func<GameCommand, bool> submit, StrategicGeography? initialGeography = null)
{
    private int pathQueries;
    private StrategicGeography? geography = initialGeography;
    private DomesticProjection? domestic;
    private WorldSnapshot? abilitySnapshot;
    private ImmutableDictionary<int, OfficerAbilities>? abilities;

    // Topology and ownership depend on settlements, not officer action flags or treasury changes.
    // Keep one lazy view per work and rebuild it when its published input changes.
    private StrategicGeography Geography
    {
        get
        {
            var world = World;
            if (geography is null || !geography.Matches(world))
            {
                geography = new(content, military, world);
                domestic = null;
            }
            return geography!;
        }
    }
    private DomesticInputs Domestic()
    {
        var currentGeography = Geography;
        domestic ??= new(engine, content, corpsId, currentGeography, recruitmentAllowed: false);
        return domestic.Domestic();
    }
    private WorldSnapshot World => engine.Snapshot;
    private CorpsState Corps => World.Corps.Single(c => c.Id == corpsId);
    private int Owner => Corps.OwnerId;
    private ImmutableDictionary<int, OfficerAbilities> Abilities
    {
        get
        {
            var world = World;
            if (!ReferenceEquals(abilitySnapshot, world))
            {
                abilities = engine.GetAbilities(world);
                abilitySnapshot = world;
            }
            return abilities!;
        }
    }
    private OfficerAbilities Ability(OfficerState p) => Abilities[p.Id];
    private int Relation(int first, int second) => StrategyPlanner.Relation(World, first, second);
    private bool Direct(SettlementState s) => s.OwnerId == Owner && Corps.Includes(s.CorpsId);
    private bool Direct(UnitState u) => u.OwnerId == Owner && Corps.Includes(u.CorpsId);
    private bool Available(OfficerState p) => !p.IsDormant && p.IsServing && p.OwnerId == Owner && !p.Acted && p.UnitId is null &&
        p.SettlementId is int home && World.Settlements.Any(s => s.Id == home && Direct(s) && !s.IsDestroyed &&
            !s.IsDormant && s.Kind == SettlementKind.City && s.Durability > 0 && s.Facility?.BuilderUnitId is null && engine.CanStartSettlementWork(s.Id)) &&
        !World.Simulation.Tasks.Any(t => t.OfficerId == p.Id);
    private int City(int id) => content.RegionCityIds.GetValueOrDefault(id, id);
    private bool Near(int source, int target) => City(source) == City(target) ||
        content.CityConnections.Any(c => c.FromCityId == City(source) && c.ToCityId == City(target));
    private WorldPosition? PlacePosition(int id) => military is not null && World.Settlements.FirstOrDefault(s => s.Id == id) is { } s &&
        military.TryPlace(s, out var p) ? p.Position : null;
    private WorldPosition? RulerPosition(int force)
    {
        var leader = World.Forces.FirstOrDefault(f => f.Id == force)?.LeaderId;
        var ruler = World.Officers.FirstOrDefault(p => p.Id == leader);
        return ruler?.UnitId is int unit ? World.Units.FirstOrDefault(u => u.Id == unit)?.Position :
            ruler?.SettlementId is int home ? PlacePosition(home) : null;
    }
    private static int Geometry(WorldPosition a, WorldPosition b) => (int)Math.Ceiling(Math.Sqrt(
        Math.Pow((double)a.X - b.X, 2) + Math.Pow((double)a.Y - b.Y, 2)) / 30);
    private bool InRange(OfficerState actor, WorldPosition? target, AiWorkRule rule) =>
        target is { } b && PlacePosition(actor.SettlementId!.Value) is { } a && Geometry(a, b) <= rule.MaximumGeometricDays;
    private GameCommand Command(Func<Guid, int, long, GameCommand> create)
    {
        long sequence = World.Simulation.NextSequence;
        return create(SimulationIdentity.Command(sequence, Owner), Owner, sequence);
    }
    internal static bool Handles(AiWork work) => work is AiWork.FalseReport or AiWork.Confuse or
        AiWork.Encourage or AiWork.Reinforce or AiWork.Alienate or AiWork.Burn or
        AiWork.Seize or AiWork.Gossip or AiWork.Gift or AiWork.RequestAttack or
        AiWork.ReturnPrisoner or AiWork.Surrender;
    private sealed record Target(int Id, int? Second = null);
    private sealed record Pair(OfficerState Actor, GameCommand Command, int Threshold);

    internal AiWorkReport Run(AiWork work, int limit, AiState state, AiCorpsState strategy)
    {
        using var diagnostics = new PathSearchDiagnostics();
        pathQueries = 0;
        int used = 0, accepted = 0, rejected = 0, empty = 0;
        AiWorkReport Report(AiWorkEnd end) => new(corpsId, work, end, used, accepted)
            { Rejected = rejected, EmptyPlans = empty, PathQueries = pathQueries, PathSearches = diagnostics.Queries,
                PathExpanded = diagnostics.Expanded, PathEndpointExpanded = diagnostics.EndpointExpanded };
        if (!AiPermissions.Allows(World, engine.Companion, Owner, work))
            return Report(AiWorkEnd.Permission);
        bool hostile = work is AiWork.Alienate or AiWork.Burn or AiWork.Seize or AiWork.Gossip or AiWork.RequestAttack;
        IEnumerable<int?> opponents = hostile
            ? StrategyPlanner.MissionOpponents(World, Corps, strategy, Geography, requireBorder: work == AiWork.Alienate)
                .Select(id => (int?)id)
            : [null];
        var rule = state.Policy.WorkRules[work];
        if (work == AiWork.RequestAttack)
        {
            var front = Fighting(state);
            opponents = opponents.Where(id => id is int enemy && NeedsHelp(enemy, front));
        }
        var commitments = new CampaignCommitments(state.Campaigns, corpsId);
        List<OfficerState>? available = null;
        bool hasOpponent = false, hasTarget = false, triedPairing = false;
        foreach (int? opponent in opponents)
        {
            hasOpponent = true;
            var targets = Targets(work, state, opponent).ToList();
            if (targets.Count == 0) continue;
            hasTarget = true;
            available ??= AvailableActors(work, commitments);
            if (available.Count == 0) return Report(AiWorkEnd.NoActors);
            var actors = available.Where(p => targets.Any(t => SourceInRange(work, p, t, rule))).ToList();
            if (actors.Count == 0) continue;
            triedPairing = true;
            while (used < limit && targets.Count > 0 && actors.Count > 0 && World.Simulation.Boundary == SimulationBoundary.Stable)
            {
                var offer = work == AiWork.Gift ? Gift(Domestic()) : null;
                if (work == AiWork.Gift && offer is null)
                {
                    used++;
                    empty++;
                    return Report(AiWorkEnd.ReserveReached);
                }
                var selected = TakePair(work, targets, actors, rule, offer, commitments);
                // Compare opponents within the first attempt. A refusal still commits the choice.
                if (selected is null && hostile && used == 0) break;
                used++;
                if (selected is null)
                {
                    if (work == AiWork.Gift) targets.RemoveAt(0);
                    empty++;
                }
                else if (submit(selected.Command)) accepted++;
                else rejected++;
            }
            if (used > 0 || limit == 0 || World.Simulation.Boundary != SimulationBoundary.Stable)
                return Report(used >= limit ? AiWorkEnd.AttemptsExhausted : AiWorkEnd.Completed);
        }
        if (!hasOpponent) return Report(strategy.Source is null ? AiWorkEnd.NoOpponent : AiWorkEnd.IneligibleOpponent);
        if (!hasTarget) return Report(AiWorkEnd.NoCandidates);
        if (!triedPairing) return Report(AiWorkEnd.NoActors);
        // No pair in any group. Repeating the same deterministic previews cannot change the result.
        used = empty = limit;
        return Report(AiWorkEnd.AttemptsExhausted);
    }

    private List<OfficerState> AvailableActors(AiWork work, CampaignCommitments commitments)
    {
        int Skill(OfficerState p) => work switch
        {
            AiWork.Burn or AiWork.Seize => Ability(p).War,
            AiWork.Reinforce => Ability(p).Leadership,
            >= AiWork.Gift and <= AiWork.Surrender => Ability(p).Politics,
            _ => Ability(p).Intelligence
        };
        var actors = World.Officers.Where(p => Available(p) && commitments.Free(p))
            .Where(p => work != AiWork.Reinforce || ReliefSourceReady(p, commitments))
            .Where(p => work switch
            {
                AiWork.Gift => true,
                AiWork.RequestAttack => Ability(p).Intelligence >= 50,
                _ => Skill(p) >= 45,
            }).ToList();
        if (work == AiWork.Alienate) actors = actors.OrderBy(Skill).ToList();
        if (work is AiWork.Gossip or AiWork.RequestAttack or AiWork.Surrender)
            actors = actors.OrderByDescending(Skill).ToList();
        return actors;
    }

    private Pair? TakePair(AiWork work, List<Target> targets, List<OfficerState> actors, AiWorkRule rule,
        GiftOffer? offer, CampaignCommitments commitments)
    {
        Pair? selected = null;
        if (work == AiWork.RequestAttack)
        {
            selected = SelectRequestPair(targets, actors, rule);
            if (selected is not null)
            {
                actors.RemoveAll(p => p.Id == selected.Actor.Id);
                var request = (RequestAttackCommand)selected.Command;
                targets.RemoveAll(t => t.Id == request.TargetForceId || t.Second == request.TargetSettlementId);
            }
        }
        else
        {
            foreach (var target in work == AiWork.Gift ? targets.Take(1).ToArray() : targets.ToArray())
            {
                selected = SelectPair(work, target, actors, rule, offer);
                if (selected is null) continue;
                // Consume a selected pair once, before relief validation or public submission.
                actors.RemoveAll(p => p.Id == selected.Actor.Id);
                if (work == AiWork.Gossip) targets.Clear(); // Both directions refer to the same pair.
                else targets.Remove(target);
                if (work == AiWork.Reinforce && !RetainsRelief(selected.Actor, commitments))
                {
                    // Work 28 consumes the pair before the final garrison check, then retries
                    // within this attempt with every actor from a failed source removed.
                    int? source = selected.Actor.SettlementId;
                    actors.RemoveAll(p => p.SettlementId == source);
                    selected = null;
                    continue;
                }
                break;
            }
        }
        return selected;
    }

    private Pair? SelectPair(AiWork work, Target target, List<OfficerState> actors,
        AiWorkRule rule, GiftOffer? offer)
    {
        var candidates = actors.Where(Available).Where(p => Spatial(work, p, target, rule));
        if (work == AiWork.RequestAttack)
        {
            var position = PlacePosition(target.Second!.Value);
            candidates = candidates.OrderBy(p => position is { } b && PlacePosition(p.SettlementId!.Value) is { } a
                ? Geometry(a, b) : int.MaxValue);
        }
        Pair? best = null;
        int bestRank = int.MinValue;
        foreach (var actor in candidates)
        {
            var command = Create(work, actor.Id, target, offer);
            var preview = engine.GetMissionDecision(context, command);
            if (preview.Advice.Rejection != CommandRejection.None || preview.Threshold is not int threshold) continue;
            if (work == AiWork.Surrender && threshold <= 0) continue;
            int score = preview.Advice.Opinion switch
            {
                AdviserOpinion.Favorable => 100,
                AdviserOpinion.Unfavorable => 0,
                AdviserOpinion.Uncertain when work is AiWork.Gift or AiWork.RequestAttack or AiWork.ReturnPrisoner => 50,
                AdviserOpinion.Unavailable when work == AiWork.RequestAttack => 50,
                AdviserOpinion.Unavailable when work == AiWork.ReturnPrisoner => Math.Min(random.Next(Best(World.Officers.Single(p => p.Id == target.Id)) + 20), 100),
                _ => threshold
            };
            int minimum = work is AiWork.Gift or AiWork.Surrender ? 33 :
                work is AiWork.FalseReport or AiWork.Confuse ? 15 : 20;
            if (score < minimum) continue;
            var pair = new Pair(actor, command, threshold);
            // B16: preserve distance order, checking the actual envoy, before consuming a combination.
            if (work == AiWork.RequestAttack) return pair;
            int rank = work == AiWork.ReturnPrisoner
                ? Ability(actor).Politics - Math.Min(Sum(actor) / 46, 10) : threshold;
            if (best is null || rank > bestRank)
            {
                best = pair;
                bestRank = rank;
            }
        }
        return best;
    }

    private Pair? SelectRequestPair(List<Target> targets, List<OfficerState> actors, AiWorkRule rule)
    {
        foreach (var force in targets.GroupBy(t => t.Id))
        {
            Pair? best = null;
            foreach (var target in force)
            {
                var pair = SelectPair(AiWork.RequestAttack, target, actors, rule, null);
                if (pair is not null && (best is null || pair.Threshold > best.Threshold)) best = pair;
            }
            if (best is not null) return best;
        }
        return null;
    }

    private int Best(OfficerState p) { var a = Ability(p); return Math.Max(Math.Max(a.War, a.Leadership), Math.Max(a.Intelligence, a.Politics)); }
    private int Sum(OfficerState p) { var a = Ability(p); return a.War + a.Leadership + a.Intelligence + a.Politics; }
    internal static GiftOffer? Gift(DomesticInputs input)
    {
        long money = Math.Min(Math.Min(GiftOffer.MaximumMoney, input.Money / 5), Math.Max(0, (input.Money - input.SalaryDemand - 2000) / 2));
        long food = Math.Min(Math.Min(GiftOffer.MaximumFood, input.Food / 5), Math.Max(0, (input.Food - input.RationDemand * 3 / 2 - 10000) / 2));
        if (money < GiftOffer.MinimumMoney && food < GiftOffer.MinimumFood) return null;
        return money >= food / 10 ? new(GiftKind.Money, (uint)money, null) : new(GiftKind.Food, (uint)food, null);
    }
    private GameCommand Create(AiWork work, int actor, Target target, GiftOffer? offer) => Command((id, owner, sequence) => work switch
    {
        AiWork.FalseReport => new UnitStrategyCommand(id, owner, sequence, actor, UnitStrategyKind.FalseReport, target.Id),
        AiWork.Confuse => new UnitStrategyCommand(id, owner, sequence, actor, UnitStrategyKind.Disorder, target.Id),
        AiWork.Encourage => new UnitStrategyCommand(id, owner, sequence, actor, UnitStrategyKind.Inspire, target.Id),
        AiWork.Reinforce => new UnitStrategyCommand(id, owner, sequence, actor, UnitStrategyKind.Reinforce, target.Id),
        AiWork.Alienate => new AlienateCommand(id, owner, sequence, actor, target.Id),
        AiWork.Burn => new BurnCommand(id, owner, sequence, actor, target.Id),
        AiWork.Seize => new SeizeCommand(id, owner, sequence, actor, target.Id),
        AiWork.Gossip => new GossipCommand(id, owner, sequence, actor, target.Id, target.Second!.Value),
        AiWork.Gift => new GiftCommand(id, owner, sequence, actor, target.Id, offer!),
        AiWork.RequestAttack => new RequestAttackCommand(id, owner, sequence, actor, target.Id, target.Second!.Value),
        AiWork.ReturnPrisoner => new ReturnPrisonerCommand(id, owner, sequence, actor, target.Second!.Value, target.Id),
        AiWork.Surrender => new DemandSurrenderCommand(id, owner, sequence, actor, target.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(work))
    });
}
