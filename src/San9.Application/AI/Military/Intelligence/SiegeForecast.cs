using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

// A single pass over the attackers, then prefix sums over the observation window.
// No movement simulation, random draws or knowledge of future tactic activations.
internal readonly record struct SiegeForecast(int TroopDays, int WallDays, long Exposure,
    long Incoming, long Total, long Melee, int Nearby, bool StrongDefense, long[]? Losses, int FirstArrival)
{
    public int FallDays => Math.Min(TroopDays, WallDays);
    // Deployment and daily battle order do not guarantee entry on the day the post falls.
    public int ReliefDeadline => Math.Max(1, FallDays - 1);

    // Extra troops can absorb casualties, but cannot postpone a breach.
    public long TroopsToHold => WallDays > ReinforcementWindow && Losses is not null ? Losses.Max() + 1 : 0;

    public int DaysHolding(long soldiers)
    {
        if (soldiers <= 0) return 0;
        if (Losses is null) return FallDays;
        for (int i = 0; i < Losses.Length; i++)
            if (Losses[i] >= soldiers) return Math.Min(i + 1, WallDays);
        return WallDays;
    }

    // A distant siege can make us too late. Only near-term damage can actually
    // reduce the advantage required before departure.
    internal long LossBefore(int days, uint garrison) => days <= 0 || Losses is null ? 0 :
        Math.Min(garrison / 2, Losses[Math.Min(days, ReinforcementWindow) - 1]);

    internal bool BeatenTo(long defense, int days)
    {
        if (Total == 0 || FirstArrival >= days || Losses is null) return false;
        int fall = Math.Max(FirstArrival, DaysHolding(defense));
        if (fall > Losses.Length) return false;
        // Against a superior rival with a full turn's head start, leave a combat
        // window for our wave to have an effect. A close race is still playable.
        bool outpaced = Total >= defense && FirstArrival + ReinforcementWindow < days;
        return fall < days || outpaced && fall <= days + ReinforcementWindow;
    }

    public bool Breach => WallDays <= ReinforcementWindow && WallDays <= TroopDays;
}
