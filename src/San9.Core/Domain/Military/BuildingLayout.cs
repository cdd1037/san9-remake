using System.Collections.Immutable;

namespace San9.Core.Domain;

public sealed partial class MilitaryRulebook
{
    // Keep one recent layout. Concurrent projections can retain their own immutable version.
    private volatile BuildingLayout? currentBuildings;

    internal BuildingLayout Buildings(IReadOnlyDictionary<int, SettlementState> places)
    {
        var layout = currentBuildings;
        if (layout is not null && layout.Matches(places)) return layout;
        layout = new(this, places);
        currentBuildings = layout;
        return layout;
    }
}

internal sealed class BuildingLayout
{
    internal readonly record struct Building(int Id, MapOccupancy Area, bool IsWork, int BaseRange);
    private readonly record struct Site(bool Destroyed, int? Type, WorldPosition? Position)
    {
        internal static Site Of(SettlementState place) =>
            new(place.IsDestroyed, place.Facility?.TypeId, place.Facility?.Position);
    }

    private readonly Dictionary<int, Site> sites;
    private readonly Lazy<Dictionary<MapCell, List<int>>> contactCells;
    internal ImmutableArray<Building> Buildings { get; }

    internal BuildingLayout(MilitaryRulebook rules, IReadOnlyDictionary<int, SettlementState> places)
    {
        sites = new(places.Count);
        var buildings = ImmutableArray.CreateBuilder<Building>(places.Count);
        foreach (var place in places.Values.OrderBy(p => p.Id))
        {
            sites.Add(place.Id, Site.Of(place));
            if (place.IsDestroyed || !rules.TryPlace(place, out var geometry)) continue;
            var area = rules.BuildingArea(geometry) with { Object = new(place.Id, true) };
            var type = geometry.FacilityTypeId is int id ? rules.Facilities[id] : null;
            // Construction can finish without changing the layout. Cache the finished range only.
            var attack = place.Facility is null ? geometry.Attack : type?.Attack;
            buildings.Add(new(place.Id, area, type?.IsWork == true, attack?.Range ?? 0));
        }
        Buildings = buildings.DrainToImmutable();
        contactCells = new(() => IndexCells(rules.Map.FineWidth, rules.Map.FineHeight));
    }

    internal bool Matches(SettlementState place) =>
        sites.TryGetValue(place.Id, out var site) && site == Site.Of(place);

    internal bool Matches(IReadOnlyDictionary<int, SettlementState> places)
    {
        if (places.Count != sites.Count) return false;
        foreach (var place in places.Values)
            if (!Matches(place)) return false;
        return true;
    }

    internal bool BlocksContact(WorldPosition point, int? target)
    {
        if (!contactCells.Value.TryGetValue(MapCoordinates.Cell(point), out var indices)) return false;
        foreach (int index in indices)
        {
            var building = Buildings[index];
            if (building.Id != target && building.Area.Contains(point)) return true;
        }
        return false;
    }

    // Water contact can hit part of a cell even when its center lies outside the building.
    private Dictionary<MapCell, List<int>> IndexCells(int width, int height)
    {
        var cells = new Dictionary<MapCell, List<int>>();
        int scale = MapCoordinates.UnitsPerCell;
        for (int i = 0; i < Buildings.Length; i++)
        {
            var area = Buildings[i].Area;
            long left = Math.Max(0, area.Left), top = Math.Max(0, area.Top);
            long right = Math.Min(width, area.Right), bottom = Math.Min(height, area.Bottom);
            if (left >= right || top >= bottom) continue;
            for (int y = (int)(top / scale); y <= (bottom - 1) / scale; y++)
            for (int x = (int)(left / scale); x <= (right - 1) / scale; x++)
            {
                var cell = new MapCell(x, y);
                if (!cells.TryGetValue(cell, out var occupants)) cells[cell] = occupants = [];
                occupants.Add(i);
            }
        }
        return cells;
    }
}
