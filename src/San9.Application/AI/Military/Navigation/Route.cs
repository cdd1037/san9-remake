using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Navigation;

internal sealed record Route(int Days, ImmutableArray<MapCell> Cells, bool Slow, bool Water, bool Obstacle,
    SettlementState? Blocker, bool HostileRegion, bool EndsOnWater)
{
    internal bool HostileBuilding => Blocker is not null;
    public int CellCount => Cells.Length;
    internal bool CrossesGarrison { get; init; }
}
