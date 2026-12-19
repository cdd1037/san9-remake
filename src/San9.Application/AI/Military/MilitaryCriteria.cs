using San9.Core.Domain;

namespace San9.Application.AI.Military;

internal static class MilitaryCriteria
{
    internal const int ResponseDays = 20;
    internal const int BarbarianWaveSize = 5;
    internal const int AttackMorale = 90;
    internal const int ReinforcementWindow = 10;
    internal const int MaxDepartureDelay = 9;
    internal static int DepartureDelay(int days, int end, bool immediate) =>
        immediate ? 0 : Math.Clamp(end - days, 0, MaxDepartureDelay);
    internal const int ConvoySize = 10000;
    internal const int MinimumRoutineLoad = 2000;

    internal static int AttackSlots(ForceState force, int attempts) =>
        force.IsBarbarian ? Math.Min(BarbarianWaveSize, attempts) : attempts;

    internal static bool FieldUnit(UnitState u) => !u.IsEmbedded && !u.IsPersonnel && u.FormationId is not null;

    internal static bool Active(UnitState u) => FieldUnit(u) &&
        u.Condition is not (UnitCondition.Routed or UnitCondition.Disguised or UnitCondition.NoFormation);

    // Confused units still occupy space but cannot be counted on to arrive and fight.
    internal static bool CanContribute(UnitState unit) => Active(unit) && unit.Condition != UnitCondition.Confused;

    internal static bool Departed(UnitState u) => Active(u) && u.HasEnteredDailyCycle;

    internal static uint MinimumAttack(SettlementState source) => source.Kind == SettlementKind.City ? 10000u : 5000u;

    // Compare a later contribution with troops already in position.
    internal static long TimelyStrength(long troops, long days) => troops * ResponseDays / (ResponseDays + days);

    internal static bool CanReceive(SettlementState place) => !place.IsDormant && !place.IsDestroyed &&
        place.Durability > 0 && place.CanHostPersons && place.Facility?.BuilderUnitId is null;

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
