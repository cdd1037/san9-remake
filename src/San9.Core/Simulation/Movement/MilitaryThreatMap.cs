using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Only range bounds are shared across seats. Activity, diplomacy and actual range are live queries.</summary>
public sealed class MilitaryThreatMap
{
    private const int Block = 8 * MapCoordinates.UnitsPerCell;
    private readonly Dictionary<(int X, int Y), List<Site>> blocks = [];

    internal sealed record Site(int Id, MapOccupancy Area, int Range, int Left, int Top,
        CombatProfile Combat, bool Rockfall);

    private static int Index(long coordinate) => (int)(Math.Max(0, coordinate) / Block);

    public MilitaryThreatMap(MilitaryRulebook rules, IEnumerable<SettlementState> settlements)
    {
        foreach (var s in settlements)
        {
            if (s.IsDestroyed || s.IsDormant || !rules.TryPlace(s, out var place) ||
                place.Attack is null || place.Combat is null) continue;
            var profile = rules.FacilityAttack(place);
            int range = rules.MaximumFacilityAttackRange(profile);
            var area = rules.BuildingArea(place);
            var site = new Site(s.Id, area, range, Index(area.Left - range), Index(area.Top - range),
                place.Combat, profile.UsesRockfallPower);
            Add(rules, site);
        }
    }

    internal MilitaryThreatMap(MilitaryRulebook rules, IEnumerable<UnitState> units)
    {
        foreach (var unit in units)
        {
            if (unit.IsEmbedded || unit.IsPersonnel || unit.FormationId is not int land ||
                rules.Purpose(land) != UnitPurpose.Combat || unit.Morale == 0 || unit.Soldiers == 0 ||
                unit.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits) ||
                unit.AutonomousReturn || unit.ContactTarget is not null || unit.ActiveEngagement || unit.PassiveEngagement ||
                rules.Formation(unit) is not { Attack: { } attack, Combat: { } combat }) continue;
            var area = MilitaryCombat.Area(unit, rules);
            int range = (int)Math.Min(int.MaxValue, (long)attack.Range + attack.MaximumElevationBonus);
            if (unit.CommanderId is not null && unit.Order is not null && rules.Formation(unit).Vision is { } vision)
                range = (int)Math.Min(int.MaxValue, Math.Max(range, (long)vision.Radius + UnitPolicyQueries.AdditionalVision(unit, rules)));
            Add(rules, new(unit.Id, area, range, Index(area.Left - range), Index(area.Top - range), combat, false));
        }
    }

    private void Add(MilitaryRulebook rules, Site site)
    {
        int right = Index(Math.Min(rules.Map.FineWidth, site.Area.Right + site.Range) - 1);
        int bottom = Index(Math.Min(rules.Map.FineHeight, site.Area.Bottom + site.Range) - 1);
        for (int y = site.Top; y <= bottom; y++)
        for (int x = site.Left; x <= right; x++)
        {
            if (!blocks.TryGetValue((x, y), out var sites)) blocks[(x, y)] = sites = [];
            sites.Add(site);
        }
    }

    internal void Collect(MapOccupancy body, int target, List<Site> result)
    {
        result.Clear();
        int left = Index(body.Left), top = Index(body.Top);
        int right = Index(body.Right - 1), bottom = Index(body.Bottom - 1);
        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
        {
            if (!blocks.TryGetValue((x, y), out var sites)) continue;
            foreach (var site in sites)
            {
                // A large body may span blocks. Visit only the first common block.
                if (site.Id != target && x == Math.Max(left, site.Left) && y == Math.Max(top, site.Top) &&
                    body.IntersectsExpanded(site.Area, site.Range)) result.Add(site);
            }
        }
    }
}
