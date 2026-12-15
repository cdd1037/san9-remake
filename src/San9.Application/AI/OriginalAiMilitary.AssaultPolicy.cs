using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Strategic strength, minimum executable wave and desired commitment are separate percentages.
    private readonly record struct AssaultPolicy(int AdvantagePercent, int MinimumPercent,
        int DemandPercent, OfficerState? Leader = null)
    {
        internal long MinimumWave(long defense) => (defense * MinimumPercent + 99) / 100;
    }

    private AssaultPolicy PolicyFor(SettlementState target, OriginalAiGroup group = OriginalAiGroup.Unassigned)
    {
        if (Coalition(target)) return new(75, 50, 200);
        int margin = group == OriginalAiGroup.Favored ? 25 : 0;
        if (Force.IsBarbarian) return new(Aggressive ? 100 : 125 + margin, 40, 200);
        var leader = (Corps.IsRoot ? Force.LeaderId : Corps.LeaderId) is int id ? engine.GetOfficer(id) : null;
        if (Aggressive) return new(100, 40, 170, leader);
        return leader?.Personality switch
        {
            0 => new(105 + margin, 60, 170, leader),
            2 => new(125 + margin, 80, 190, leader),
            3 => new(140 + margin, 90, 220, leader),
            _ => new(115 + margin, 70, 200, leader)
        };
    }

    private (long Demand, long Relief) OpeningDemand(SettlementState target, List<AttackSource> sources,
        AssaultPolicy policy, long garrison, long defense)
    {
        // The first team deploys at full capacity. Only a second team can change the allocation.
        var first = sources.MinBy(s => s.Days)!;
        var origin = first.Origin;
        bool canAdd = limit - attempts > 1 && (sources.Count > 1 || origin.Officers.Length >= 3 &&
            origin.Potential >= (long)Capacity(origin.Officers[0]) + MinimumAttack(origin.Place));
        int percent = policy.DemandPercent;
        if (canAdd && policy.Leader is { } leader) percent += AssessAssault(leader, target, first);

        // Unissued relief can justify a larger opening wave, never veto a viable attack.
        long relief = 0;
        if (!Force.IsBarbarian && Fortified(target) && CanReceive(target))
        {
            relief = defense - target.Soldiers;
            if (canAdd && sources.Sum(s => s.Origin.Potential) > (garrison + relief) * percent / 100)
                relief += PotentialRelief(target, first.Days);
        }
        return ((garrison + relief) * percent / 100, relief);
    }

    private int AssessAssault(OfficerState leader, SettlementState target, AttackSource main)
    {
        // Use the earliest projected column and the strongest resident defender.
        // Only an already viable opening wave needs this estimate.
        int attack = Ability(main.Origin.Officers[0]).Leadership;
        int defense = ResidentLeadership(target);

        int adjustment = Math.Clamp((defense - attack) / 3, -10, 10);
        adjustment += Math.Min(10, main.Days / ReinforcementWindow * 2);
        if (!Fortified(target)) adjustment -= 5;
        else if (target.Durability >= 200)
            adjustment += HasSiegeOption(main.Origin, target) ? -5 : 5;

        // A less experienced decision maker stays closer to the temperament baseline.
        var ability = Ability(leader);
        int judgment = (int)Math.Min(100, ((long)ability.Leadership + ability.Intelligence) / 2);
        return Math.Clamp(adjustment, -15, 15) * judgment / 100;
    }

    private int ResidentLeadership(SettlementState target)
    {
        int best = 0;
        foreach (var p in World.Officers)
            if (p.SettlementId == target.Id && p.OwnerId == target.OwnerId && p.IsServing && !p.IsDormant && p.UnitId is null)
                best = Math.Max(best, Ability(p).Leadership);
        return best;
    }

    private bool HasSiegeOption(AttackOrigin origin, SettlementState target)
    {
        var area = rules.SettlementArea(target);
        foreach (var f in rules.Formations.Values)
            if (IsSiege(f.Id) && f.Combat is not null && f.DeploymentCost <= Corps.Treasury.Money &&
                f.SoldierCapacity >= MinimumAttack(origin.Place) && rules.CanSelectFormation(Force, f.Id) &&
                rules.CanAttackTarget(f.Attack, area, true) &&
                (f.RequiredTacticId is not int tactic || HasTactic(origin.Officers, tactic))) return true;
        return false;
    }
}
