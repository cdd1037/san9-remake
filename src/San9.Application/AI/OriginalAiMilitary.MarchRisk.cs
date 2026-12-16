using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private Dictionary<int, Battery>? batteries;

    private Battery EnemyBattery(int id)
    {
        batteries ??= [];
        if (batteries.TryGetValue(id, out var known)) return known;
        var site = engine.GetSettlement(id)!;
        long free = Fortified(site) ? site.Soldiers : 0;
        foreach (var unit in World.Units)
            if (unit.OwnerId != site.OwnerId && Active(unit) && unit.ContactTarget is { IsSettlement: true } hit && hit.Id == id)
                free = Math.Max(0, free - unit.Soldiers);
        return batteries[id] = new(site, new(site.Soldiers, site.Morale, ResidentLeadership(site), 1, 10), free);
    }

    private MarchRisk? AssessMarch(SettlementState source, int target, Route route,
        int land, int? naval, uint soldiers, int leadership, bool entering = false)
        => AssessMarch(source.Morale, target, route, land, naval, soldiers, leadership, entering);

    private MarchRisk? AssessMarch(int morale, int target, Route route,
        int land, int? naval, uint soldiers, int leadership, bool entering = false, int departureDelay = 0)
    {
        if (route.Days <= (entering ? 1 : 0) || route.Cells.IsDefaultOrEmpty) return null;
        var threats = Navigation.Threats(Owner, land, naval, soldiers, target, route.Cells, route.Days, entering,
            Geography.FireMap(rules), departureDelay);
        bool sorties = route.CrossesGarrison && !entering && route.Days + departureDelay > ReinforcementWindow && !Force.IsBarbarian;
        if (threats.Count == 0 && !sorties) return null;
        var column = new CombatStrength(soldiers, morale, leadership, 1, 10);
        var risk = new MarchRisk();
        foreach (var hit in threats)
        {
            if (!hit.IsSettlement)
            {
                if (hit.Soldiers > risk.Interceptors.GetValueOrDefault(hit.Id).Troops)
                    risk.Interceptors[hit.Id] = (hit.Soldiers, hit.Start, hit.End);
                continue;
            }
            var battery = EnemyBattery(hit.Id);
            if (!risk.Sites.TryGetValue(hit.Id, out var exposure)) risk.Sites[hit.Id] = exposure = new(battery);
            uint damage = CombatMath.TroopDamage(battery.Strength, column, hit.Attack, hit.Defense, false, 0, hit.Rockfall);
            exposure.Days += hit.End - hit.Start;
            exposure.First = Math.Min(exposure.First, hit.Start);
            if (risk.Strongest is null || exposure.Guard > risk.Strongest.Guard) risk.Strongest = exposure;
            risk.Loss += damage * (hit.End - hit.Start);
            if (damage > 0) risk.Fire.Add(new(hit.Id, hit.Start, hit.End, damage));
        }
        if (sorties) ProjectSorties(target, route, rules.Travel(land, naval, soldiers), soldiers, risk, departureDelay);
        if (risk.Sites.Count + risk.Interceptors.Count > 1) CheckFlanks(threats, risk);
        return risk.Sites.Count + risk.Interceptors.Count == 0 ? null : risk;
    }

    private MarchRisk? ReturnRisk(SettlementState source, Sortie plan)
    {
        var cmd = plan.Command;
        return AssessMarch(source, cmd.Order.SettlementId!.Value, plan.Route, cmd.FormationId, cmd.NavalFormationId,
            cmd.Soldiers, cmd.OfficerIds.Max(id => Abilities[id].Leadership), entering: true);
    }
}
