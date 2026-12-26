using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI.Military;

internal static class MilitaryCriteria
{
    internal static readonly UnitPolicies MarchPolicies = new(false, false, false, true);
    internal static readonly UnitPolicies EscortPolicies = new(true, false, true, true);
    internal const int ResponseDays = 20;
    internal const int BarbarianWaveSize = 5;
    internal const int AttackMorale = 90;
    internal const int RequestMorale = 70;
    internal const int ReinforcementWindow = 10;
    internal const int MaxDepartureDelay = 9;
    internal const int ConvoySize = 10000;
    internal const int MinimumRoutineLoad = 2000;

    internal static (int Bonus, int AdvantageReduction) PlayerAttack(PlayerPressureLevel level) => level switch
    {
        PlayerPressureLevel.Normal => (5000, 5),
        PlayerPressureLevel.Strong => (15000, 10),
        PlayerPressureLevel.Extreme => (30000, 15),
        _ => (0, 0)
    };

    internal static int MarchMoraleLoss(int days) => days / 2 + days % 2;

    // The minimum scales with the uncovered force. A large army can take several sorties.
    internal static uint MinimumInterception(SettlementState source, long need)
    {
        uint column = MinimumAttack(source);
        return (uint)Math.Clamp((need + 2) / 3, column / 2, column);
    }

    internal static uint InterceptionSize(SettlementState source, long available, uint capacity, long need)
    {
        uint minimum = MinimumInterception(source, need);
        long amount = Math.Min(Math.Min(available, capacity), Math.Max(need, minimum));
        return need > 0 && amount >= minimum ? (uint)amount : 0;
    }

    // Terrain, strength estimates and actual relief must refer to the same march equipment.
    internal static (int Land, int? Naval)? MarchFormation(MilitaryRulebook rules, MilitaryAiDefinition policy) =>
        policy.Formations.TryGetValue(AiFormationRole.March, out int land) &&
        rules.ValidFormationPair(land, rules.BasicNavalFormationId) &&
        rules.Formations[land] is { TravelMode: TravelMode.Land, MovementBudget: > 0 }
            ? (land, rules.BasicNavalFormationId) : null;

    internal static int AttackSlots(ForceState force, int attempts) =>
        force.IsBarbarian ? Math.Min(BarbarianWaveSize, attempts) : attempts;

    internal static bool FieldUnit(UnitState u) => !u.IsEmbedded && !u.IsPersonnel && u.FormationId is not null;

    internal static bool Active(UnitState u) => FieldUnit(u) &&
        u.Condition is not (UnitCondition.Routed or UnitCondition.Disguised or UnitCondition.NoFormation);

    // Confused units still occupy space but cannot be counted on to arrive and fight.
    internal static bool CanContribute(UnitState unit) => FieldUnit(unit) && unit.CanReceiveOrders;

    internal static bool Departed(UnitState u) => Active(u) && u.HasEnteredDailyCycle;

    internal static uint MinimumAttack(SettlementState source) => source.Kind == SettlementKind.City ? 10000u : 5000u;

    // Compare a later contribution with troops already in position.
    internal static long TimelyStrength(long troops, long days) => troops * ResponseDays / (ResponseDays + days);

    internal static bool CanReceive(SettlementState place) => !place.IsDormant && !place.IsDestroyed &&
        place.Durability > 0 && place.CanHostPersons && place.Facility?.BuilderUnitId is null;

    internal static MilitaryOrder InterceptOrder(UnitState target) =>
        new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = target.Id };

    internal static bool ReturningTo(UnitState unit, int home) => unit.EffectiveOrder is
        { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: int destination } && destination == home;

    internal static bool OppositeSides(WorldPosition a, WorldPosition b, WorldPosition p) =>
        (long)(a.X - p.X) * (b.X - p.X) + (long)(a.Y - p.Y) * (b.Y - p.Y) < 0;

    // A reference for opportunity cost, not a range limit. Only whole extra xun reduce the
    // contribution. Explicit objectives and neighboring footholds tolerate longer approaches.
    internal static int PreferredDays(SettlementState target) => target.Kind == SettlementKind.City ? 60 : 24;

    // A trained city short of less than one routine shipment can use normal
    // staffing and supply. A persistent emergency still takes precedence.
    internal static bool Stabilized(SettlementState place) => place.Morale >= AttackMorale &&
        (place.Soldiers >= MinimumAttack(place) || place.Kind == SettlementKind.City &&
            MinimumAttack(place) - place.Soldiers < MinimumRoutineLoad);
}
