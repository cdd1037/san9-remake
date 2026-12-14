using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Some formations keep advancing while already shooting. The route ends at their stopping
    // point, so use actual reach for fire already possible or within one more map cell.
    private int FirstFireDays(SettlementState home, UnitState attacker, int eta)
    {
        if (eta <= attacker.DepartureDaysRemaining || attacker.ActiveWaypoint is not null) return eta;
        var formation = rules.Formation(attacker);
        if (formation.Attack is not { Range: > 1, RequiresWaterContact: false } attack) return eta;
        var area = new MapOccupancy(attacker.Position, rules.UnitFootprint(attacker));
        var target = rules.SettlementArea(home);
        int range = rules.AttackRange(attack, area, target, true);
        if (range <= 0) return eta;
        if (area.IntersectsExpanded(target, range)) return attacker.DepartureDaysRemaining;
        int next = (int)Math.Min(int.MaxValue, (long)range + MapCoordinates.UnitsPerCell);
        return area.IntersectsExpanded(target, next)
            ? Math.Min(eta, attacker.DepartureDaysRemaining + 1) : eta;
    }

    // A field order can reduce enemy strength, but does not stop an attacker firing at the garrison.
    // Estimate one order interval of exposure, including troops already assigned an interceptor.
    private long GarrisonExposure(UnitState attacker, int eta, int horizon = ReinforcementWindow)
    {
        if (eta >= horizon) return 0;
        var formation = rules.Formation(attacker);
        int percent = formation.Attack?.RangedSiege == true || HasRole(formation.Id, OriginalAiFormationRole.SiegeTower)
            ? 40 : 10;
        int shooters = 0;
        foreach (int id in attacker.MemberPositions.Keys)
        {
            if (engine.GetOfficer(id)?.EquippedTacticId is not int tacticId ||
                !rules.Tactics.TryGetValue(tacticId, out var tactic) ||
                tactic is not { Effect: TacticEffect.Martial, AffectsFacilities: true } ||
                !rules.SupportsTactic(tactic, formation, engine.Companion) ||
                rules.TacticContactRange(tactic, formation, engine.Companion) is not null) continue;
            if (++shooters == 4) break;
        }
        // Short-range opponents without ranged tactics are handled by the normal field balance.
        if (shooters == 0 && formation.Attack is not { Range: > 1 }) return 0;
        percent += 5 * shooters;
        int days = horizon - Math.Max(0, eta);
        return (long)attacker.Soldiers * percent * days / (100 * ReinforcementWindow);
    }

    private int GarrisonCaution()
    {
        int? leader = Corps.IsRoot ? Force.LeaderId : Corps.LeaderId;
        return Aggressive ? 10 : (leader is int id ? engine.GetOfficer(id)?.Personality : null) switch
        {
            0 => 15,
            2 => 30,
            3 => 35,
            _ => 25
        };
    }

    private long GarrisonFloor(SettlementState home, long exposure)
    {
        if (exposure == 0) return 0;
        int buffer = GarrisonCaution();
        if (home.Morale < 50) buffer += 10;
        return exposure + exposure * buffer / 100;
    }

    // Only divert an existing local interception when the garrison itself is unlikely to last
    // half a turn. Keep pressure on breachers and on siege units the building cannot answer.
    private UnitState? EmergencyReturn(SettlementState home, UnitState[] attackers, UnitState[] available)
    {
        if (attackers.Length == 0 || !available.Any(u => u.ServicePlaceId == home.Id &&
            u.EffectiveOrder?.Kind == MilitaryOrderKind.AttackUnit)) return null;
        long losses = 0;
        foreach (var enemy in attackers)
        {
            const int horizon = ReinforcementWindow / 2;
            losses += GarrisonExposure(enemy, FirstFireDays(home, enemy, horizon), horizon);
        }
        long ready = home.Soldiers;
        if (ready >= losses) return null;
        const int deadline = 3;
        foreach (var unit in World.Units)
        {
            if (unit.OwnerId != Owner || !Active(unit) || !ReturningTo(unit, home.Id) ||
                !ArrivesWithin(unit, unit.EffectiveOrder!, deadline)) continue;
            ready += unit.Soldiers;
            if (ready >= losses) return null;
        }
        UnitState? best = null;
        int days = deadline + 1;
        foreach (var unit in available)
        {
            if (unit.ServicePlaceId != home.Id || unit.CommandedThisXun ||
                unit.EffectiveOrder is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int target } ||
                !attackers.Any(a => a.Id == target && !Breaching(a.FormationId)) ||
                OrderQuery.IsUnansweredSiege(target, home.Id) ||
                UnitTo(unit, home.Id) is not { } route || route.Days >= days) continue;
            best = unit;
            days = route.Days;
        }
        return best;
    }

    private long SortieReserve(SettlementState home, bool unanswered)
    {
        var risk = Forecast(home);
        long normal = unanswered ? 8000 : 8000 + 4000 * Math.Min(5, risk.Nearby);
        if (risk.StrongDefense && !unanswered) normal = Math.Max(normal, risk.Melee);
        return Math.Max(normal, GarrisonFloor(home, risk.Exposure));
    }
}
