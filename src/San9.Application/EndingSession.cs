using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

internal static class EndingSession
{
    internal static SavedEnding? RestoreSelection(WorldSnapshot world, SavedEnding? selection)
    {
        if (selection is null) return null;
        if (world.Simulation.Boundary != SimulationBoundary.Terminal || world.Simulation.TerminalReason != "conquest" ||
            world.Simulation.TerminalWinnerId is not int winner || !Enum.IsDefined(selection.Policy))
            throw new ArgumentException("Invalid saved ending selection.");
        if (!world.Simulation.Controls.Any(c => c.ForceId == winner && c.Kind == ControllerKind.Player))
            throw new ArgumentException("Saved ending requires a player victory.");
        if (selection.Officeholders is { } officeholders)
        {
            var members = world.Officers.Where(p => !p.IsDormant && p.IsServing && p.OwnerId == winner).Select(p => p.Id).ToHashSet();
            var ruler = world.Forces.Single(f => f.Id == winner).LeaderId;
            int[] ids = [officeholders.ChancellorId, officeholders.MarshalId, officeholders.ProtectorId, officeholders.SuccessorId];
            if (ids.Distinct().Count() != 4 || ids.Any(id => id == ruler || !members.Contains(id)))
                throw new ArgumentException("Invalid saved ending officeholders.");
        }
        if (selection.Result is not { } result || !Enum.IsDefined(result.Outcome) || result.DecisiveStage is < 1 or > 4)
            throw new ArgumentException("Invalid saved ending result.");
        return selection;
    }

    internal static EndingSnapshot? Create(ScenarioSessionDefinition definition, WorldSnapshot world)
    {
        var content = definition.Content;
        if (world.Simulation.Boundary != SimulationBoundary.Terminal || content.Ending is null) return null;
        var terminal = TerminalEvaluation.Evaluate(world, content.Terminal);
        if (terminal.Route != TerminalRoute.PlayerVictoryEnding || terminal.WinningForceId is not int winner) return null;
        return EndingSnapshotFactory.Create(world, winner, content.Ending, definition.Rules.Abilities, definition.Rules.Treasures);
    }

    internal static EndingResult Resolve(ScenarioSessionDefinition definition, WorldSnapshot world, EndingSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var snapshot = Create(definition, world) ?? throw new ArgumentException("No player victory ending is available.");
        return EndingResolution.Resolve(snapshot, selection.Officeholders, selection.Policy);
    }
}
