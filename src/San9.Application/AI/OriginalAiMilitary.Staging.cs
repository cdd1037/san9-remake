using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Compare one forward post against a complete, already legal direct assault. No second leg
    // is issued or credited. Once stationed, the officers participate in normal planning again.
    private List<(PreparedDeployment Ready, long Credit)>? StageAssault(SettlementState target,
        List<(PreparedDeployment Ready, long Credit)> direct, int arrival, long spareMoney)
    {
        if (target.Kind != SettlementKind.City || target.OwnerId is null ||
            !Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int march) ||
            !rules.Formations.TryGetValue(march, out var fast)) return null;
        var main = direct.MaxBy(p => p.Ready.Command.Soldiers).Ready.Command;
        if (!IsSiege(main.FormationId) || main.DepartureDelayDays > 0 ||
            fast.MovementBudget <= rules.Formations[main.FormationId].MovementBudget ||
            engine.GetSettlement(main.SettlementId) is not { Kind: SettlementKind.City } home ||
            direct.Any(p => p.Ready.Command.SettlementId != home.Id) || IsAttackDestination(home.Id)) return null;

        int? ship = rules.BasicNavalFormationId;
        long expense = (long)fast.DeploymentCost + (ship is int id ? rules.Formations[id].DeploymentCost : 0);
        if (expense * direct.Count > spareMoney || !rules.ValidFormationPair(march, ship)) return null;
        long troops = direct.Sum(p => (long)p.Ready.Command.Soldiers);
        int staff = direct.Sum(p => p.Ready.Command.OfficerIds.Length);
        var stop = WorkSources.Where(s => s.Id != home.Id && Geography.Borders(s.Id, target.Id) &&
                (s.Soldiers == 0 || s.Morale >= 90) && (long)s.Soldiers + s.Wounded + troops <= s.SoldierCapacity &&
                s.Soldiers >= Reserve(s) && !IsAttackDestination(s.Id) && Pressure(s.Id, true).Length == 0 &&
                People(s.Id).Length + staff > direct.Count)
            .MinBy(s => TravelEstimate(s, target, (main.FormationId, main.NavalFormationId)));
        if (stop is null || World.Units.Any(u => u.OwnerId == Owner && u.EffectiveOrder is
            { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport } order && order.SettlementId == stop.Id)) return null;

        var enter = new MilitaryOrder(MilitaryOrderKind.Return, null, stop.Id);
        int travelDays = 0;
        foreach (var (ready, _) in direct)
        {
            // Marching formations can grow at troop thresholds. RouteFrom shares identical profiles.
            if (RouteFrom(home, march, ship, enter, Policies(true), ready.Command.Soldiers) is not
                { Obstacle: false, HostileBuilding: false, HostileRegion: false } move ||
                AssessMarch(home, stop.Id, move, march, ship, ready.Command.Soldiers,
                    ready.Command.OfficerIds.Max(id => Abilities[id].Leadership), entering: true) is not null) return null;
            travelDays = Math.Max(travelDays, move.Days);
        }
        if (travelDays >= arrival ||
            RouteFrom(stop, main.FormationId, main.NavalFormationId, main.Order, Policies(), main.Soldiers) is not
                { HostileBuilding: false, Obstacle: false, EndsOnWater: false } attack ||
            !WorthStaging(home.Morale, troops, stop, arrival, travelDays, attack.Days) ||
            AssessMarch(stop, target.Id, attack, main.FormationId, main.NavalFormationId, main.Soldiers,
                main.OfficerIds.Max(id => Abilities[id].Leadership)) is not null) return null;

        var batch = engine.PrepareDeployments(context);
        var staged = new List<(PreparedDeployment, long)>(direct.Count);
        foreach (var (ready, credit) in direct)
        {
            var command = ready.Command with
            {
                FormationId = march, NavalFormationId = ship, Order = enter, DepartureDelayDays = 0,
                Positions = ready.Command.Positions.Clear(), Policies = Policies(true), ConfirmAttack = false
            };
            if (batch.TryPrepare(command, out var next) != CommandRejection.None) return null;
            staged.Add((next!, credit));
        }
        return staged;
    }

    // Both plans march under the same exposure assumptions. Only the intermediate departure
    // requires a new planning turn and another morale check. No additional path queries.
    internal static bool WorthStaging(int morale, long troops, SettlementState stop, int direct, int first, int last)
    {
        static int Loss(int days) => (days + 1) / 2;

        (int DaysSaved, int MoraleSaved) Compare(int delay)
        {
            int approach = first + delay, assault = last + delay;
            int merged = (int)((troops * (morale - Loss(approach)) + (long)stop.Soldiers * stop.Morale) /
                (troops + stop.Soldiers));
            int departure = (approach + 9) / 10 * 10;
            if (merged < 90)
            {
                departure += 10;
                merged = 90;
            }
            int directMorale = morale - Loss(direct + delay);
            return (direct + delay - departure - assault, merged - Loss(assault) - directMorale);
        }

        var normal = Compare(0);
        if (normal.DaysSaved < 0 || normal.MoraleSaved < 0 ||
            normal.DaysSaved < ReinforcementWindow && normal.MoraleSaved < 10) return false;
        var late = Compare(2);
        return late.DaysSaved > -ReinforcementWindow && late.MoraleSaved >= 0;
    }
}
