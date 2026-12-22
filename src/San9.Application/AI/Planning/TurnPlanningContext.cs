using San9.Application.Diagnostics;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Planning;

/// <summary>One session operation shares immutable terrain routes and the current ownership graph across seats.</summary>
internal sealed class TurnPlanningContext(ScenarioInitialState content, MilitaryRulebook? military)
{
    internal AttackTrial? Trial { get; init; }
    internal AttackDiagnostics? Diagnostics { get; init; }
    internal TerrainRoutes TerrainRoutes { get; } = new();
    private MilitaryRouteQueryContext? navigation;
    internal MilitaryRouteQueryContext Routes(WorldSnapshot world, MilitaryRulebook rules) =>
        navigation = new(world, rules, navigation);

    private StrategicGeography? current;
    internal StrategicGeography Get(WorldSnapshot world)
    {
        if (current is null || !current.Matches(world)) current = new(content, military, world);
        return current;
    }
}
