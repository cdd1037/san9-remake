using Godot;
using San9.Content.Text;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>Published layout is shared by drawing and picking, independent of draw callbacks.</summary>
internal sealed class MapAnnotationLayer
{
    private sealed record Entry(MapObjectTarget Target, Vector2 Position, double GroundDepth, string Name, uint Soldiers,
        int Morale, int Durability, int MaxDurability, string[] Icons, Rect2? HitBounds, bool IsWork = false,
        bool ShowCommandMark = false);
    private Entry[] _entries = [];
    public bool HasAnimatedBars { get; private set; }
    public void Prepare(MapDisplayFrame frame, Font font, TextCatalog texts, int? commandMarkForceId, int commandMarkWidth)
    {
        List<Entry> entries = [];
        foreach (var building in frame.Region.Buildings)
        {
            var value = frame.Region.Scene.Settlements[building.Id];
            var bounds = frame.Region.Scene.AnnotationBounds(building);
            if (!frame.Region.Bounds.Intersects(bounds)) continue;
            entries.Add(new(new(building.Id, false), bounds.Position, building.X + building.Y, value.ResolveName(texts), value.Soldiers,
                value.Morale, value.Durability, value.MaxDurability, value.Icons.ToArray(), null, value.IsWork));
        }
        int fontSize = GameTextStyles.Building(false).FontSize;
        foreach (var unit in frame.Region.Units.Where(u => frame.Region.Scene.Playback.IsUnitVisible(u, frame.ViewportBounds)).Select(frame.Region.Scene.Playback.Sample))
        {
            string name = unit.CommanderNameKey is { } key ? texts.Resolve(key) + "队" : "部队";
            var state = frame.Region.Scene.RuntimeUnit(unit.Id);
            bool showCommandMark = state.OwnerId == commandMarkForceId && state.CommandedThisXun;
            float width = Math.Max(76, font.GetStringSize(name, fontSize: fontSize).X + (showCommandMark ? commandMarkWidth : 0));
            var bounds = new Rect2(unit.LabelX, unit.LabelY, width, 47 + font.GetDescent(fontSize));
            if (!frame.Region.Bounds.Intersects(bounds)) continue;
            entries.Add(new(new(unit.Id, true), new(unit.LabelX, unit.LabelY), unit.Depth, name, unit.Soldiers,
                unit.Morale, 0, 0, frame.Region.Scene.State.UnitPurpose(state) switch
                {
                    San9.Core.Domain.UnitPurpose.Construction => ["construction"],
                    San9.Core.Domain.UnitPurpose.Transport => ["transport"],
                    _ => []
                }, bounds, ShowCommandMark: showCommandMark));
        }
        // Both kinds share the same ground-depth scale (cell X + Y). Label offsets and elevation
        // affect placement, not overlap order; stable ties preserve the scene's insertion order.
        _entries = entries.OrderBy(e => e.GroundDepth).ToArray();
        HasAnimatedBars = _entries.Any(e => !e.IsWork && Animated(e.Morale, 100) || !e.Target.IsUnit && Animated(e.Durability, e.MaxDurability));
        static bool Animated(int value, int maximum) => BuildingInfoGeometry.FillWidth(value, maximum) > 0 &&
            BuildingInfoGeometry.FillState(value, maximum) != "normal";
    }
    public IEnumerable<MapObjectTarget> Hits(Vector2 point)
    {
        for (int i = _entries.Length - 1; i >= 0; i--)
            if (_entries[i].HitBounds is { } bounds && bounds.HasPoint(point)) yield return _entries[i].Target;
    }
    public void Draw(Node2D target, Font font, TextureScope textures, MapObjectTarget? hovered,
        Func<Vector2, Vector2> project, float zoom, double barTime)
    {
        // Promote only presentation; hit candidates retain a stable order while hovering.
        foreach (var entry in _entries.OrderBy(entry => entry.Target == hovered))
        {
            target.DrawSetTransform(project(entry.Position), 0, Vector2.One * zoom);
            var style = GameTextStyles.Building(hovered == entry.Target);
            if (entry.IsWork)
            {
                Bar("durability", entry.Durability, entry.MaxDurability, Vector2.Zero, entry.Target.Id);
                GameTextPresenter.Draw(target, font, entry.Name, new(0, 31), style);
                continue;
            }
            int firstBarY = entry.Target.IsUnit ? 20 : 16;
            // Calibrated for the 16px map font: 2px outlined digit bounds plus a 1px gap.
            int soldiersY = firstBarY - 3;
            GameTextPresenter.Draw(target, font, entry.Soldiers.ToString(System.Globalization.CultureInfo.InvariantCulture),
                new(0, soldiersY), style, HorizontalAlignment.Right, 72);
            if (!entry.Target.IsUnit) Bar("durability", entry.Durability, entry.MaxDurability, new(0, 16), entry.Target.Id);
            Bar("morale", entry.Morale, 100, new(0, entry.Target.IsUnit ? 20 : 29), entry.Target.Id);
            GameTextPresenter.Draw(target, font, entry.Name, new(0, entry.Target.IsUnit ? 47 : 53), style);
            if (entry.ShowCommandMark)
                target.DrawTexture(textures.Get("icon-commanded", target),
                    new(font.GetStringSize(entry.Name, fontSize: style.FontSize).X, 31));
            foreach (string icon in entry.Icons) target.DrawTexture(textures.Get("icon-" + icon, target), entry.Target.IsUnit ? new(2, 0) : icon == "emperor" ? new(96, 17) : new(75, 17));
        }
        target.DrawSetTransform(Vector2.Zero);
        void Bar(string kind, int current, int maximum, Vector2 point, int objectId)
        {
            target.DrawTexture(textures.Get($"bar-{kind}-frame", target), point);
            int width = BuildingInfoGeometry.FillWidth(current, maximum);
            if (width == 0) return;

            var blend = MapInfoBarAnimation.Sample(current, maximum, barTime, objectId);
            Layer("normal", blend.Normal);
            Layer("warning", blend.Warning);
            Layer("critical", blend.Critical);
            void Layer(string state, float opacity)
            {
                if (opacity <= 0) return;
                var fill = textures.Get($"bar-{kind}-{state}", target);
                target.DrawTextureRectRegion(fill, new(point + new Vector2(3, 3), new Vector2(width, fill.GetHeight())),
                    new(0, 0, width, fill.GetHeight()), new Color(1, 1, 1, opacity));
            }
        }
    }
}
