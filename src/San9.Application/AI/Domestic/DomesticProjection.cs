using System.Collections.Immutable;
using San9.Application.AI.Planning;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Domestic;

internal sealed class DomesticProjection(SimulationEngine engine, ScenarioInitialState content, int corpsId,
    StrategicGeography geography, bool recruitmentAllowed)
{
    private readonly Dictionary<int, int> salaries = content.Information.Offices.ToDictionary(o => o.Id, o => o.Salary);
    private WorldSnapshot? accountWorld;
    private EconomicAccount? account;
    private WorldSnapshot? projected;
    private DomesticInputs? inputs;
    private ImmutableDictionary<int, OfficerAbilities>? abilitySource;
    private ImmutableDictionary<int, OfficerAbilities> ownAbilities = ImmutableDictionary<int, OfficerAbilities>.Empty;
    private HashSet<int> ownPeople = [];
    private int? abilityOwner;

    internal DomesticInputs Domestic()
    {
        var world = engine.Snapshot;
        if (ReferenceEquals(projected, world)) return inputs!;
        var corps = world.Corps.Single(c => c.Id == corpsId);
        var accountPlaces = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && s.OwnerId == corps.OwnerId &&
            corps.Includes(s.CorpsId)).ToArray();
        var places = accountPlaces.Where(s => s.CanHostPersons && engine.CanStartSettlementWork(s.Id)).ToArray();
        var busy = world.Simulation.Tasks.Where(t => t.ForceId == corps.OwnerId).Select(t => t.OfficerId).ToHashSet();
        var available = world.Officers.Where(o => !o.IsDormant && o.OwnerId == corps.OwnerId && o.IsServing && !o.Acted &&
            o.UnitId is null && o.SettlementId is not null && !busy.Contains(o.Id)).ToLookup(o => o.SettlementId!.Value);
        var budget = Budget();
        var source = engine.GetAbilities(world);
        int ownCount = 0;
        bool membershipChanged = abilityOwner != corps.OwnerId;
        foreach (var person in world.Officers)
            if (person.OwnerId == corps.OwnerId)
            {
                ownCount++;
                membershipChanged |= !ownPeople.Contains(person.Id);
            }
        membershipChanged |= ownCount != ownPeople.Count;
        if (membershipChanged)
            ownPeople = world.Officers.Where(o => o.OwnerId == corps.OwnerId).Select(o => o.Id).ToHashSet();
        if (membershipChanged || !ReferenceEquals(abilitySource, source))
            ownAbilities = source.Where(p => ownPeople.Contains(p.Key)).ToImmutableDictionary();
        abilityOwner = corps.OwnerId;
        abilitySource = source;
        projected = world;
        return inputs = new(corps.OwnerId, corps.Treasury.Money, corps.Treasury.Food, budget.SalaryDemand, budget.RationDemand, recruitmentAllowed,
            places.Select(s => new DomesticSite(DomesticObservation.Settlement(s, corps.Id, corps.Treasury.Money, corps.Treasury.Food,
                available[s.Id].Select(o => o.Id).ToImmutableArray()), s.Kind == SettlementKind.City,
                geography.HasFrontierInCity(s.Id, corps.OwnerId), geography.Priority(s.Id, corps.OwnerId))).ToImmutableArray(), ownAbilities,
            budget.RecruitmentRations());
    }

    internal DomesticSettlementObservation? Observe(int id)
    {
        var corps = engine.GetCorps(corpsId) ?? throw new InvalidOperationException("Unknown corps.");
        if (engine.GetSettlement(id) is not { IsDormant: false, IsDestroyed: false, CanHostPersons: true } place ||
            place.OwnerId != corps.OwnerId || !corps.Includes(place.CorpsId) ||
            !engine.CanStartSettlementWork(id))
            return null;
        return DomesticObservation.Settlement(place, corpsId, corps.Treasury.Money, corps.Treasury.Food, []);
    }

    internal EconomicAccount Budget()
    {
        var world = engine.Snapshot;
        if (!ReferenceEquals(accountWorld, world))
        {
            account = EconomicAccount.Capture(world, corpsId, salaries, engine.Companion);
            accountWorld = world;
        }
        return account!;
    }
}
