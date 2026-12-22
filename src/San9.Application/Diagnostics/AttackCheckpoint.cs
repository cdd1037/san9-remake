using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Diagnostics;

public sealed record AttackCheckpoint(GameClock Clock, long Days, int? TargetOwnerId, uint? TargetSoldiers,
    long DeployedToTarget, ForceFacts[] Forces, AllianceState? Alliance, ForceRelation[] HostileRelations);

public sealed record ForceFacts(int ForceId, bool IsBarbarian, bool IsEliminated, GameClock? EliminatedAt,
    int[] CityIds, int[] HarborIds, int[] FortifiedFacilityIds, long Population, TroopFacts Troops,
    TreasuryFacts Money, TreasuryFacts Food, int[] OfficerIds, int AvailableOfficers, int[] CaptiveIds,
    long CombatDeployed, long BattleSoldierLoss, long BattleDead, int CitiesCaptured, int CitiesLost);

public sealed record TroopFacts(long Garrison, long Combat, long Transport, long Construction,
    long Reinforcements, long Other, long Wounded);

public sealed record TreasuryFacts(long Stock, long UnitCargo, long Income, long Expense, long TransferIn, long TransferOut);

// One accumulator per branch. Checkpoints copy counters so later events cannot change earlier observations.
internal sealed class AttackObservations(int forceId, int targetId, MilitaryRulebook? rules, IReadOnlyCollection<int> fortifiedTypes)
{
    internal GameClock? FirstDeployment { get; private set; }
    internal GameClock? FirstStrike { get; private set; }
    internal GameClock? FirstCapture { get; private set; }
    private long deployedToTarget;

    private sealed class Flows
    {
        private long income, expense, transferIn, transferOut;

        internal void Add(ResourceChangedEvent change)
        {
            long amount = change.Actual;
            if (change.Reason is "transport-load" or "transport-unload" or "corps-created" or "corps-changed" ||
                change.Reason.EndsWith("corps-dissolved", StringComparison.Ordinal))
            {
                if (amount > 0) transferIn += amount;
                else transferOut -= amount;
            }
            else if (amount > 0) income += amount;
            else expense -= amount;
        }

        internal TreasuryFacts Read(long stock, long cargo) => new(stock, cargo, income, expense, transferIn, transferOut);
    }

    private sealed class Counters
    {
        internal readonly Flows Money = new(), Food = new();
        internal GameClock? EliminatedAt;
        internal long CombatDeployed, Loss, Dead;
        internal int Captured, Lost;
    }

    private readonly Dictionary<int, Counters> counters = [];

    private Counters For(int id)
    {
        if (!counters.TryGetValue(id, out var value)) counters.Add(id, value = new());
        return value;
    }

    private UnitPurpose? Purpose(UnitState unit) => unit.IsPersonnel || unit.IsEmbedded || unit.FormationId is not int id
        ? null : rules?.Purpose(id);

    internal void ObserveOrders(GameClock clock, AttackDiagnostics trace)
    {
        foreach (var order in trace.Submissions)
        {
            if (!order.Accepted || order.Command.Order.SettlementId != targetId) continue;
            FirstDeployment ??= clock;
            deployedToTarget += order.Command.Soldiers;
        }
    }

    internal void Observe(SessionResult result)
    {
        foreach (var e in result.Events)
        {
            switch (e)
            {
                case ResourceChangedEvent { Account.Kind: ResourceOwnerKind.Corps, Actual: not 0,
                    Resource: ResourceKind.Money or ResourceKind.Food } change:
                    var owner = For(change.CorpsOwnerId ?? throw new InvalidOperationException("Missing treasury owner."));
                    (change.Resource == ResourceKind.Money ? owner.Money : owner.Food).Add(change);
                    break;
                case UnitDeployedEvent deployed:
                    var unit = result.Snapshot.Units.Single(u => u.Id == deployed.UnitId);
                    if (Purpose(unit) == UnitPurpose.Combat) For(unit.OwnerId).CombatDeployed += unit.Soldiers;
                    break;
                case BattleDamageEvent hit:
                    if (hit.Source?.ForceId == forceId && hit.SettlementId == targetId) FirstStrike ??= hit.Clock;
                    if (hit.Target?.ForceId is not int defender) break;
                    var losses = For(defender);
                    losses.Loss += hit.SoldierLoss;
                    losses.Dead += hit.Dead;
                    break;
                case SettlementCapturedEvent { Destroyed: false, Result.OwnerId: int winner } taken:
                    if (winner == forceId && taken.SettlementId == targetId) FirstCapture ??= taken.Clock;
                    if (taken.Result.Kind != SettlementKind.City) break;
                    For(winner).Captured++;
                    if (taken.PreviousOwnerId is int previous) For(previous).Lost++;
                    break;
                case ForceEliminatedEvent eliminated:
                    For(eliminated.ForceId).EliminatedAt = eliminated.Clock;
                    break;
            }
        }
    }

    internal AttackCheckpoint Read(WorldSnapshot world, GameClock start)
    {
        var target = world.Settlements.FirstOrDefault(s => s.Id == targetId);
        var forces = world.Forces.Where(f => !f.IsDormant).OrderBy(f => f.Id).ToArray();
        var alive = forces.Where(f => !f.IsEliminated).Select(f => f.Id).ToHashSet();
        var busy = world.Simulation.Tasks.Select(t => t.OfficerId).ToHashSet();
        var settlements = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed)
            .OrderBy(s => s.Id).ToLookup(s => s.OwnerId);
        var officers = world.Officers.Where(p => !p.IsDormant && (p.IsServing || p.Status == OfficerStatus.Captive))
            .OrderBy(p => p.Id).ToLookup(p => p.OwnerId);
        var fieldUnits = world.Units.ToLookup(u => u.OwnerId);
        var corpsByForce = world.Corps.ToLookup(c => c.OwnerId);
        var missions = world.Simulation.Tasks.Where(t => t.Reinforcements is not null)
            .ToLookup(t => t.ForceId, t => t.Reinforcements!);
        return new(world.Clock, world.Clock.DayNumber - start.DayNumber, target?.OwnerId, target?.Soldiers, deployedToTarget,
            [.. forces.Select(ReadForce)], world.Simulation.Alliance,
            [.. world.Relations.Where(r => alive.Contains(r.FirstId) && alive.Contains(r.SecondId) &&
                DiplomacyMath.RelationBand(r.Value) == ForceRelationBand.Hostile).OrderBy(r => r.FirstId).ThenBy(r => r.SecondId)]);

        ForceFacts ReadForce(ForceState force)
        {
            int id = force.Id;
            var totals = For(id);
            var places = settlements[id];
            var cities = places.Where(s => s.Kind == SettlementKind.City).ToArray();
            var facilities = places.Where(s => s.Kind == SettlementKind.Facility).ToArray();
            var corps = corpsByForce[id];
            var people = officers[id];
            var units = fieldUnits[id];
            var troops = units.ToLookup(Purpose);
            var reinforcements = missions[id];
            long Soldiers(UnitPurpose? purpose) => troops[purpose].Sum(u => (long)u.Soldiers);
            return new(id, force.IsBarbarian, force.IsEliminated, totals.EliminatedAt,
                [.. cities.Select(s => s.Id)], [.. facilities.Where(s => rules?.IsHarbor(s) == true).Select(s => s.Id)],
                [.. facilities.Where(s => rules?.TryPlace(s, out var p) == true && p.FacilityTypeId is int type &&
                    fortifiedTypes.Contains(type)).Select(s => s.Id)], cities.Sum(s => (long)s.Population),
                new(places.Sum(s => (long)s.Soldiers), Soldiers(UnitPurpose.Combat), Soldiers(UnitPurpose.Transport),
                    Soldiers(UnitPurpose.Construction), reinforcements.Sum(t => (long)t.Soldiers), Soldiers(null),
                    places.Sum(s => (long)s.Wounded) + units.Sum(u => (long)u.Wounded) + reinforcements.Sum(t => (long)t.Wounded)),
                totals.Money.Read(corps.Sum(c => (long)c.Treasury.Money), units.Sum(u => (long)u.CargoMoney)),
                totals.Food.Read(corps.Sum(c => (long)c.Treasury.Food), units.Sum(u => (long)u.CargoFood)),
                [.. people.Select(p => p.Id)], people.Count(p => p.IsServing && p.SettlementId is not null &&
                    p.UnitId is null && !p.Acted && !busy.Contains(p.Id)),
                [.. people.Where(p => p.Status == OfficerStatus.Captive).Select(p => p.Id)],
                totals.CombatDeployed, totals.Loss, totals.Dead, totals.Captured, totals.Lost);
        }
    }
}
