using San9.Mod.Hosting;

namespace Samples.RecruitBonus;

public static class RecruitBonus
{
    [ModInitializer]
    public static void Initialize(ModContext context)
    {
        context.RegisterRecruitCount(input => (int)Math.Min(int.MaxValue, input.Current * 5L / 4));
        context.Log("征兵上限提高 25%");
    }
}
