using San9.Mod.Hosting;

namespace Samples.CommanderBonus;

public static class CommanderBonus
{
    [ModInitializer]
    public static void Initialize(ModContext context)
    {
        uint bonus = context.Settings.TryGetProperty("bonus", out var setting) ? setting.GetUInt32() : 2000u;
        context.RegisterCommanderCapacity(input => checked(input.Current + bonus));
        context.Log($"指挥兵力上限 +{bonus}");
    }
}
