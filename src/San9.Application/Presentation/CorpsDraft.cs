using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

public enum CorpsOperation { Create, Change, Dissolve }

public sealed class CorpsDraft
{
    private readonly GameSession session;
    private readonly Guid commandId = Guid.NewGuid();
    private readonly ForceState playerForce;
    private readonly int? rulerPlace;
    private ImmutableArray<int> originalCities;
    private int? requestedGovernorId;
    private ImmutableHashSet<int>? governorCandidates;
    private GameCommand? previewCommand;
    private CommandPreparationPreview? preview;
    public StrategySnapshot View { get; }
    public CorpsOperation Operation { get; private set; }
    public CorpsState? Selected { get; private set; }
    public int? CorpsId => Selected?.Id;
    public ImmutableArray<int> Cities { get; private set; } = [];
    public uint Money { get; private set; }
    public uint Food { get; private set; }
    public CorpsDelegation Policy { get; private set; } = new GeneralDelegation();
    public bool IsCurrent => session.Snapshot.Revision == View.World.Revision;
    public ImmutableArray<CorpsState> Corps { get; }
    private CorpsState Root { get; }
    private CorpsTerritoryPlan Territory => CorpsTerritoryPlan.ForCities(View.World.Settlements, View.RegionCityIds,
        playerForce.Id, CorpsId, Cities, rulerPlace);
    public uint MaximumMoney => (uint)Math.Min(uint.MaxValue, (ulong)Root.Treasury.Money + (Selected?.Treasury.Money ?? 0));
    public uint MaximumFood => (uint)Math.Min(uint.MaxValue, (ulong)Root.Treasury.Food + (Selected?.Treasury.Food ?? 0));
    public bool CanCreate => Corps.Length < GovernanceRulebook.MaximumCorpsPerForce &&
        View.World.Settlements.Any(s => CorpsTerritoryPlan.CanAssignCity(s, Root, null, rulerPlace));
    public ImmutableArray<int> CityCandidates => View.World.Settlements
        .Where(s => CorpsTerritoryPlan.CanAssignCity(s, Root, Operation == CorpsOperation.Change ? CorpsId : null, rulerPlace))
        .Select(s => s.Id).Order().ToImmutableArray();
    public ImmutableHashSet<int> GovernorCandidates =>
        !IsCurrent || session.IsExecuting || Operation == CorpsOperation.Dissolve || Cities.IsEmpty ? [] :
        governorCandidates ??= Territory.GovernorCandidates(playerForce, View.World.Officers, View.World.Units.ToDictionary(u => u.Id))
            .Select(p => p.Id).ToImmutableHashSet();

    public CorpsDraft(GameSession session)
    {
        this.session = session;
        View = session.View;
        playerForce = View.World.Forces.Single(f => f.Id == View.RequirePlayerForce());
        rulerPlace = View.Officers.Single(p => p.Id == playerForce.LeaderId).ServicePlaceId;
        Corps = View.World.Corps.Where(c => c.OwnerId == playerForce.Id).OrderBy(c => c.Id).ToImmutableArray();
        Root = Corps.Single(c => c.IsRoot);
        SetOperation(CorpsOperation.Create);
    }
    public void SetOperation(CorpsOperation operation)
    {
        Operation = operation;
        LoadCorps(operation == CorpsOperation.Create ? null : Corps.FirstOrDefault(c => !c.IsRoot));
    }
    public bool SelectCorps(int id)
    {
        var corps = Corps.SingleOrDefault(c => c.Id == id);
        if (!IsCurrent || corps is null || corps.IsRoot) return false;
        LoadCorps(corps);
        return true;
    }
    private void LoadCorps(CorpsState? corps)
    {
        Selected = corps;
        originalCities = Cities = corps is null ? [] : View.World.Settlements
            .Where(s => s.CorpsId == corps.Id && s.Kind == SettlementKind.City).Select(s => s.Id).Order().ToImmutableArray();
        Money = corps?.Treasury.Money ?? 0;
        Food = corps?.Treasury.Food ?? 0;
        Policy = corps?.Delegation ?? new GeneralDelegation();
        requestedGovernorId = null;
        governorCandidates = null;
    }
    public bool SetGovernor(int id)
    {
        if (!GovernorCandidates.Contains(id)) return false;
        requestedGovernorId = id;
        return true;
    }
    public bool SetCities(IEnumerable<int> ids)
    {
        var cities = ids.Order().ToImmutableArray();
        if (!IsCurrent || cities.Distinct().Count() != cities.Length || cities.Except(CityCandidates).Any()) return false;
        if (Cities.SequenceEqual(cities)) return true;
        Cities = cities;
        governorCandidates = null;
        if (requestedGovernorId is int id && !GovernorCandidates.Contains(id)) requestedGovernorId = null;
        if (Operation == CorpsOperation.Create)
        {
            var counts = Counts;
            Money = counts.TotalPeople == 0 ? 0 : (uint)((UInt128)MaximumMoney * counts.People / counts.TotalPeople);
            Food = counts.TotalSoldiers == 0 ? 0 : (uint)((UInt128)MaximumFood * counts.Soldiers / counts.TotalSoldiers);
        }
        return true;
    }
    public void SetMoney(uint amount) => Money = amount;
    public void SetFood(uint amount) => Food = amount;
    public void SetPolicy(CorpsDelegation policy) => Policy = policy;
    public bool HasInput => Operation == CorpsOperation.Create || CorpsId is not null;
    public CommandPreparationPreview Preview
    {
        get
        {
            if (!IsCurrent || session.IsExecuting) return new(CommandRejection.NotStable, null, null);
            if (!HasInput) return new(CommandRejection.InvalidCorps, null, null);
            var command = CreateCommand();
            if (previewCommand != command)
            {
                preview = session.Preview(new("player"), command);
                previewCommand = command;
            }
            return preview!;
        }
    }
    public CommandRejection Rejection => Preview.Rejection;
    public int? GovernorId => Operation is CorpsOperation.Create or CorpsOperation.Change ? Preview.GovernorId : Selected?.LeaderId;
    public ImmutableArray<int> PolicyTargets(bool force)
    {
        if (!IsCurrent) return [];
        var candidates = force ? View.Forces.Select(f => f.Id) : View.Settlements.Select(s => s.Id);
        return candidates.Where(id => session.CanSelectCorpsDelegation(new("player"), playerForce.Id,
            force ? new DefeatForceDelegation(id) : new CaptureSettlementDelegation(id))).Order().ToImmutableArray();
    }
    public bool HasChanges => Operation switch
    {
        CorpsOperation.Change => Selected is {} corps &&
            (requestedGovernorId is int governor && governor != corps.LeaderId ||
             Money != corps.Treasury.Money || Food != corps.Treasury.Food || Policy != corps.Delegation ||
             !Cities.SequenceEqual(originalCities)),
        _ => true
    };
    public bool CanExecute => HasChanges && Rejection == CommandRejection.None;

    public (ulong People, ulong TotalPeople, ulong Soldiers, ulong TotalSoldiers) Counts
    {
        get
        {
            var territory = Territory;
            var pool = View.World.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && s.OwnerId == playerForce.Id &&
                (Root.Includes(s.CorpsId) || s.CorpsId == CorpsId || territory.Transfers(s.Id)))
                .Select(s => s.Id).ToHashSet();
            var places = territory.Assigned;
            var units = View.World.Units.Where(u => u.OwnerId == playerForce.Id &&
                (Root.Includes(u.CorpsId) || u.CorpsId == CorpsId || territory.Transfers(u))).ToArray();
            var unitIds = units.Select(u => u.Id).ToHashSet();
            var selectedUnits = units.Where(territory.Assigns).Select(u => u.Id).ToHashSet();
            var people = View.Officers.Where(p => p.IsServing && p.OwnerId == playerForce.Id &&
                (p.UnitId is int unit ? unitIds.Contains(unit) : p.ServicePlaceId is int home && pool.Contains(home))).ToArray();
            ulong assigned = (ulong)people.Count(p => p.UnitId is int unit ? selectedUnits.Contains(unit) : p.ServicePlaceId is int home && places.Contains(home));
            ulong soldiers = (ulong)View.World.Settlements.Where(s => places.Contains(s.Id)).Sum(s => (long)s.Soldiers + s.Wounded) +
                (ulong)units.Where(u => selectedUnits.Contains(u.Id)).Sum(u => (long)u.Soldiers + u.Wounded);
            ulong total = (ulong)View.World.Settlements.Where(s => pool.Contains(s.Id)).Sum(s => (long)s.Soldiers + s.Wounded) +
                (ulong)units.Sum(u => (long)u.Soldiers + u.Wounded);
            return (assigned, (ulong)people.Length, soldiers, total);
        }
    }

    public GameCommand CreateCommand()
    {
        int force = playerForce.Id;
        long sequence = View.World.Simulation.NextSequence;
        return Operation switch
        {
            CorpsOperation.Create => new CreateCorpsCommand(commandId, force, sequence, Cities, Money, Food, Policy)
                { GovernorId = requestedGovernorId },
            CorpsOperation.Change => new ChangeCorpsCommand(commandId, force, sequence, CorpsId!.Value, Cities, Money, Food, Policy)
                { GovernorId = requestedGovernorId },
            CorpsOperation.Dissolve => new DissolveCorpsCommand(commandId, force, sequence, CorpsId!.Value),
            _ => throw new InvalidOperationException("Unknown corps operation.")
        };
    }
}
