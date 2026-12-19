using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal static class AiPermissions
{
    internal static bool PlayerForce(WorldSnapshot world, int forceId) =>
        world.Simulation.Controls.Any(c => c.ForceId == forceId && c.Kind == ControllerKind.Player);

    internal static AutomaticCorpsOptions CorpsOptions(WorldSnapshot world, CompanionSettings companion, int forceId) =>
        PlayerForce(world, forceId)
            ? companion.PlayerDelegatedCorpsOptions : companion.ComputerCorpsOptions;

    internal static bool Allows(WorldSnapshot world, CompanionSettings companion, int forceId, AiWork work)
    {
        if (work == AiWork.CreateCorps) return CorpsOptions(world, companion, forceId).AutomaticOrganization;
        if (!StrategyActions.Handles(work)) return true;
        bool player = PlayerForce(world, forceId);
        var strategy = player ? companion.PlayerDelegatedStrategyPermissions : companion.ComputerStrategyPermissions;
        var diplomacy = player ? companion.PlayerDelegatedDiplomacyPermissions : companion.ComputerDiplomacyPermissions;
        return work switch
        {
            AiWork.FalseReport => strategy.FalseReport,
            AiWork.Confuse => strategy.Disorder,
            AiWork.Encourage => strategy.Inspire,
            AiWork.Reinforce => strategy.Reinforce,
            AiWork.Alienate => strategy.Alienate,
            AiWork.Burn => strategy.Burn,
            AiWork.Seize => strategy.Seize,
            AiWork.Gossip => strategy.Gossip,
            AiWork.Gift => diplomacy.Gift,
            AiWork.RequestAttack => diplomacy.RequestAttack,
            AiWork.ReturnPrisoner => diplomacy.ReturnPrisoner,
            AiWork.Surrender => diplomacy.Surrender,
            _ => true,
        };
    }
}
