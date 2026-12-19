using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Deployment;

internal sealed record Sortie(DeployUnitCommand Command, Route Route, bool Occupation);

internal readonly record struct AssaultMix(long Siege, long Field, long SiegeRisk = 0, long FieldRisk = 0)
{
    private const int RiskDays = 2 * ReinforcementWindow;
    private const int MinimumSiegePercent = 45;

    internal AssaultMix Add(bool siege, uint soldiers, long risk = 0) => siege
        ? this with { Siege = Siege + soldiers, SiegeRisk = SiegeRisk + risk }
        : this with { Field = Field + soldiers, FieldRisk = FieldRisk + risk };

    internal bool CanEscort(uint soldiers, int days)
    {
        // Leave a small margin below half because entire teams must take the same role.
        int exposure = Math.Min(days, RiskDays);
        long siege = Siege - SiegeRisk * exposure / RiskDays;
        long field = Field - FieldRisk * exposure / RiskDays;
        return siege * 100 >= (siege + field + soldiers) * MinimumSiegePercent;
    }
}

// In-flight support counts towards the role balance. Only new departures can synchronize.
internal readonly record struct AssaultWave(AssaultMix Mix, int Span, long ExpectedRelief, int First = int.MaxValue, int Last = 0, bool Detachment = false)
{
    internal AssaultWave Add(Sortie plan, bool siege) => new(Mix.Add(siege, plan.Command.Soldiers), Span, ExpectedRelief,
        Math.Min(First, plan.Route.Days), Math.Max(Last, plan.Route.Days));

    // Use the checked route to estimate whether the preferred alternative can
    // catch up. Only the subsequent route check can authorize the switch.
    internal bool StillLate(int days, FormationRule current, FormationRule alternative)
    {
        long latest = (long)First + Span;
        return days > latest && (long)days * current.MovementBudget > latest * alternative.MovementBudget;
    }

    internal int Miss(int days) => Span == 0 ? 0 : Math.Max(0, Math.Max(days - First, Last - days) - Span);
}

// Commandable is the physical limit after leaving a resident. Depth only credits
// funded follow-up teams, discounted by their wait. First can fight this turn.
internal readonly record struct StrengthEstimate(long First, long Depth, int Teams, long Cost, long Commandable);
