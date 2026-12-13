using HarmonyLib;
using San9.Core.Domain;

namespace Samples.RewardBonus;

[HarmonyPatch(typeof(PersonnelRewardMath), nameof(PersonnelRewardMath.Gain))]
internal static class RewardBonus
{
    [HarmonyPostfix]
    private static void Apply(int loyalty, ref int __result) => __result = Math.Min(100 - loyalty, __result + 1);
}
