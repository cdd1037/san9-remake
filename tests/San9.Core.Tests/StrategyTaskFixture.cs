using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

internal static class StrategyTaskFixture
{
    internal static PersistentTask SetSuccessRoll(WorldState world, int roll)
    {
        var mutation = world.BeginMutation();
        var task = Assert.Single(mutation.Simulation.Tasks);
        task = task with { Journey = task.Journey! with { SuccessRoll = roll } };
        mutation.SetSimulation(mutation.Simulation with { Tasks = [task] });
        world.Commit(mutation);
        return task;
    }
}
