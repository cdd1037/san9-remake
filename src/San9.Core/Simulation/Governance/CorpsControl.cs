using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Authority follows force ownership and root/delegated membership; assistance is host configuration.</summary>
public static class CorpsControl
{
    public static string ControllerId(int corpsId) => $"corps:{corpsId}";

    internal static bool IsPlayerForce(WorldMutation world, int forceId) =>
        world.Simulation.Controls.Any(c => c.ForceId == forceId && c.Kind == ControllerKind.Player);

    internal static bool IsPlayerRoot(WorldMutation world, int forceId, int? corpsId) =>
        IsPlayerForce(world, forceId) && (corpsId is null || world.Corps[corpsId.Value].IsRoot);

    public static bool CanIssuePlayerOrders(CorpsState corps, CompanionSettings companion) =>
        corps.IsRoot || companion.AllowDelegatedCorpsOrders;

    // Root assistance belongs to the player. Delegated orders retain their issuer even
    // if the corps is later dissolved or the officer changes assignments.
    public static bool IsPlayerTask(ControlSeat seat, PersistentTask task, IEnumerable<CorpsState> corps) =>
        seat.Kind == ControllerKind.Player && seat.ForceId == task.ForceId &&
        (task.ControllerId == seat.ControllerId || corps.Any(c => c.OwnerId == task.ForceId &&
            c.IsRoot && ControllerId(c.Id) == task.ControllerId));

    public static bool CanControlSettlement(WorldSnapshot world, ControlSeat seat, CommandContext context, int settlementId,
        CompanionSettings? companion = null)
    {
        var settings = companion ?? CompanionSettings.Default;
        var automatic = AutomaticCorps(world.Corps, seat, context, settings);
        if (automatic is null && seat.ControllerId != context.ControllerId) return false;
        return OwnPlace(world.Corps, seat, automatic, world.Settlements.FirstOrDefault(s => s.Id == settlementId), settings);
    }

    public static bool CanControlUnit(WorldSnapshot world, ControlSeat seat, CommandContext context, int unitId,
        CompanionSettings? companion = null)
    {
        var settings = companion ?? CompanionSettings.Default;
        var automatic = AutomaticCorps(world.Corps, seat, context, settings);
        if (automatic is null && seat.ControllerId != context.ControllerId) return false;
        return OwnUnit(world.Corps, seat, automatic, world.Units.FirstOrDefault(u => u.Id == unitId), settings);
    }

    private static CorpsState? AutomaticCorps(IEnumerable<CorpsState> corps, ControlSeat seat, CommandContext context,
        CompanionSettings companion, bool localSearch = false) =>
        corps.FirstOrDefault(c => c.OwnerId == seat.ForceId && ControllerId(c.Id) == context.ControllerId &&
            (!c.IsRoot || seat.Kind == ControllerKind.Automatic || companion.PlayerCorpsAutomation == PlayerCorpsAutomationMode.Full ||
             localSearch && companion.PlayerCorpsAutomation == PlayerCorpsAutomationMode.DomesticAndSearch && companion.PlayerAutoSearchEnabled));

    private static bool OwnPlace(IEnumerable<CorpsState> corps, ControlSeat seat, CorpsState? automatic, SettlementState? place, CompanionSettings companion) =>
        place?.OwnerId == seat.ForceId && OwnCorps(corps, seat, automatic, place.CorpsId, companion);

    private static bool OwnUnit(IEnumerable<CorpsState> corps, ControlSeat seat, CorpsState? automatic, UnitState? unit, CompanionSettings companion) =>
        unit?.OwnerId == seat.ForceId && OwnCorps(corps, seat, automatic, unit.CorpsId, companion);

    private static bool OwnCorps(IEnumerable<CorpsState> corps, ControlSeat seat, CorpsState? automatic, int? corpsId, CompanionSettings companion)
    {
        // An omitted reference denotes the force's root.
        if (automatic is not null) return automatic.Includes(corpsId);
        return corpsId is null || corps.Any(c => c.Id == corpsId && c.OwnerId == seat.ForceId &&
            (seat.Kind == ControllerKind.Player ? CanIssuePlayerOrders(c, companion) : c.IsRoot));
    }

    internal static CommandRejection Authorize(WorldState world, ControlSeat seat, CommandContext context, GameCommand command,
        CompanionSettings? companion = null)
    {
        var settings = companion ?? CompanionSettings.Default;
        if (seat.ForceId != command.IssuerId) return CommandRejection.NotActiveController;
        bool localSearch = command is SearchCommand { OfficerIds.IsDefaultOrEmpty: false } local &&
            local.OfficerIds.Length == 1 && world.GetOfficer(local.OfficerIds[0])?.SettlementId == local.DestinationId;
        var automatic = AutomaticCorps(world.Corps, seat, context, settings, localSearch);
        if (automatic is null && seat.ControllerId != context.ControllerId) return CommandRejection.NotActiveController;
        if (automatic is null && !world.Corps.Any(c => c.OwnerId == command.IssuerId)) return CommandRejection.None;
        if (command is SetCorpsDelegationCommand)
            return automatic is null ? CommandRejection.None : CommandRejection.NotActiveController;
        bool ControlsPlace(int id) => OwnPlace(world.Corps, seat, automatic, world.GetSettlement(id), settings);
        bool OwnPerson(int id) => world.GetOfficer(id)?.SettlementId is int home && ControlsPlace(home);
        // The ruler retains force-wide personnel transfers across delegated corps.
        bool TransferPlace(int id) => automatic is null && seat.Kind == ControllerKind.Player
            ? world.GetSettlement(id)?.OwnerId == command.IssuerId : ControlsPlace(id);
        bool TransferPerson(int id) => world.GetOfficer(id) is { } person &&
            person.OwnerId == command.IssuerId && person.SettlementId is int home && TransferPlace(home);
        bool ControlsUnit(int id) => world.GetUnit(id) is { } unit && OwnUnit(world.Corps, seat, automatic, unit, settings) &&
            (automatic is null || seat.Kind != ControllerKind.Player || !unit.CommandedThisXun);
        bool permitted = command switch
        {
            WaitCommand => true,
            ExecutePrisonerCommand execute => world.GetOfficer(execute.OfficerId)?.UnitId is int detention
                ? ControlsUnit(detention) : OwnPerson(execute.OfficerId),
            SelectTacticCommand tactic => world.GetOfficer(tactic.OfficerId)?.UnitId is int unit
                ? ControlsUnit(unit) : OwnPerson(tactic.OfficerId),
            DeployUnitCommand deploy => ControlsPlace(deploy.SettlementId),
            TransportUnitCommand transport => ControlsPlace(transport.SettlementId),
            SetUnitPoliciesCommand policies => ControlsUnit(policies.UnitId),
            DemolishFacilityCommand demolish => ControlsPlace(demolish.SettlementId),
            ConstructFacilityCommand construct => ControlsPlace(construct.SettlementId),
            OrderUnitsCommand orders => !orders.Units.IsDefaultOrEmpty && orders.Units.All(u => u is not null && ControlsUnit(u.UnitId)),
            OrderUnitCommand order => ControlsUnit(order.UnitId),
            ReformUnitCommand reform => ControlsUnit(reform.UnitId),
            FoodTradeCommand trade => ControlsPlace(trade.SettlementId),
            DevelopCommand develop => develop.Development is not null && ControlsPlace(develop.Development.SettlementId),
            RecruitOfficersCommand recruit => !recruit.OfficerIds.IsDefault && recruit.OfficerIds.All(OwnPerson),
            BurnCommand burn => OwnPerson(burn.OfficerId),
            OfficerStrategyCommand strategies => !strategies.OfficerIds.IsDefaultOrEmpty && strategies.OfficerIds.All(OwnPerson),
            AlienateCommand alienate => OwnPerson(alienate.OfficerId),
            SeizeCommand seize => OwnPerson(seize.OfficerId),
            GossipCommand gossip => OwnPerson(gossip.OfficerId),
            GiftCommand gift => OwnPerson(gift.OfficerId),
            ReturnPrisonerCommand prisoner => OwnPerson(prisoner.OfficerId),
            RequestAttackCommand request => OwnPerson(request.OfficerId),
            DemandSurrenderCommand surrender => OwnPerson(surrender.OfficerId),
            UnitStrategyCommand strategy => OwnPerson(strategy.OfficerId),
            SearchCommand search => !search.OfficerIds.IsDefault && search.OfficerIds.All(OwnPerson),
            MoveOfficersCommand move => !move.OfficerIds.IsDefault && move.OfficerIds.All(TransferPerson) && TransferPlace(move.DestinationId),
            _ => automatic is null || automatic.IsRoot
        };
        return permitted ? CommandRejection.None : CommandRejection.NotActiveController;
    }
}
