using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

public enum UnitCommandKind { Attack, March, Transport, Retreat }

public sealed class UnitCommandTargets : MilitaryTargets
{
    public UnitState Unit { get; }
    public UnitCommandKind Kind { get; }
    public UnitPurpose Purpose => View.UnitPurpose(Unit);
    private static readonly IReadOnlyDictionary<UnitCommandKind, string> Commands = new Dictionary<UnitCommandKind, string>
    {
        [UnitCommandKind.Attack] = "attack", [UnitCommandKind.March] = "march",
        [UnitCommandKind.Retreat] = "retreat", [UnitCommandKind.Transport] = "redirect-transport"
    };
    public static string CommandId(UnitCommandKind kind) => Commands[kind];
    public static UnitCommandKind? CommandKind(string id) =>
        Commands.FirstOrDefault(pair => pair.Value == id) is { Value: not null } match ? match.Key : null;
    protected override bool CanProceed => true;
    protected override uint Soldiers => View.World.Units.Single(u => u.Id == MovingUnitId).Soldiers;
    protected override int FormationId => Unit.FormationId!.Value;
    protected override int? NavalFormationId => Unit.NavalFormationId;
    public override bool IsDeployment => false;
    public override bool CanStationOfficers => Kind == UnitCommandKind.Transport;
    public override MilitaryTarget Source => new(Unit.Id, true);
    protected override WorldPosition? Start(UnitTravel travel, IReadOnlyList<MapOccupancy> occupancy) => Unit.Position;

    public UnitCommandTargets(StrategySnapshot view, int unitId, UnitCommandKind kind)
        : this(view, SourceUnit(view, unitId, kind), kind) { }

    private UnitCommandTargets(StrategySnapshot view, UnitState unit, UnitCommandKind kind)
        : base(view, view.MilitaryRules!, unit.OwnerId, null, unit.Id, kind)
    {
        Unit = unit; Kind = kind; Policies = unit.Policies;
        var current = unit.Order;
        StationOfficers = CanStationOfficers && current?.StationOfficers == true;
        var target = current?.UnitId is int enemy ? new MilitaryTarget(enemy, true) :
            current?.SettlementId is int place ? new MilitaryTarget(place, false) : (MilitaryTarget?)null;
        if (target is { } selected && Candidates.ContainsKey(selected))
        {
            Select(selected);
            if (unit.Waypoint is { } via) SetWaypointPosition(via);
        }
        else if (target is { } existing && current is not null &&
            view.OrderQuery.CanAssign(unit.Id, current))
            PreviewExistingOrder(existing, unit.Waypoint);
    }

    private static UnitState SourceUnit(StrategySnapshot view, int unitId, UnitCommandKind kind)
    {
        string command = CommandId(kind);
        if (view.MilitaryRules is null || !MapCommandMenu.Unit(view, unitId).Any(e => e.Id == command && e.Enabled))
            throw new ArgumentException("Unit command is unavailable.", nameof(unitId));
        return view.World.Units.Single(u => u.Id == unitId);
    }

    private MilitaryArrivalForecast? _forecast;
    protected override MilitaryOrder OrderFor(MilitaryTarget target) => Kind == UnitCommandKind.Transport
        ? new(MilitaryOrderKind.Transport, null, target.Id) : base.OrderFor(target);
    private (MilitaryOrder Order, UnitPolicies Policies, WorldPosition? Waypoint)? _request;
    private ArrivalEstimate? _arrival;
    public override ArrivalEstimate EstimateArrival()
    {
        if (Selected is not { } target) return new(ArrivalEstimateStatus.NotApplicable);
        var request = (OrderFor(target), Policies, WaypointPosition);
        if (_request != request)
        {
            _arrival = (_forecast ??= new(View.World, Rules)).EstimateOrder(Unit.Id, request.Item1, Policies, WaypointPosition, marchRetreat: MarchRetreat);
            _request = request;
        }
        return _arrival!;
    }

    public override OrderUnitCommand CreateCommand(Guid commandId, long sequence, bool confirmAttack = false) =>
        new(commandId, OwnerId, sequence, Unit.Id, ReadyOrder() with { StationOfficers = StationOfficers })
        { Policies = Policies, Waypoint = WaypointPosition, ConfirmAttack = confirmAttack, MarchRetreat = MarchRetreat };
}
