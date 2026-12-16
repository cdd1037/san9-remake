using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Intelligence;

// A single pass over the attackers, then prefix sums over the ten possible starting days.
// No movement simulation, random draws or knowledge of future tactic activations.
internal readonly record struct SiegeForecast(int TroopDays, int WallDays, long Exposure,
    long Incoming, long Total, long Melee, int Nearby, bool StrongDefense, long[]? Losses)
{
    public int FallDays => Math.Min(TroopDays, WallDays);
    // Deployment and daily battle order do not guarantee entry on the day the post falls.
    public int ReliefDeadline => Math.Max(1, FallDays - 1);

    public int DaysHolding(long soldiers)
    {
        if (soldiers <= 0) return 0;
        if (Losses is null) return FallDays;
        for (int i = 0; i < Losses.Length; i++)
            if (Losses[i] >= soldiers) return Math.Min(i + 1, WallDays);
        return WallDays;
    }
    public bool Breach => WallDays <= ReinforcementWindow && WallDays <= TroopDays;
}
