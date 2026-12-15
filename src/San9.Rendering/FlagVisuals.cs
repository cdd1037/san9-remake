using System.Collections.Concurrent;
using San9.Content.Authoring;
using San9.Content.Maps;
using San9.Core.Domain;

namespace San9.Rendering;

public static class FlagVisuals
{
    public static bool IsFlag(string key) => key.StartsWith("flag-", StringComparison.Ordinal) ||
        key.StartsWith("unit-flag-", StringComparison.Ordinal);

    public static IReadOnlyDictionary<string, MapAnimationClip> Clips(MapAnimationClip[] clips)
    {
        var source = clips.ToDictionary(c => c.Id);
        var generated = new ConcurrentDictionary<string, MapAnimationClip>();
        return new FlagCatalog<MapAnimationClip>(source, id =>
        {
            if (source.ContainsKey(id)) return null;
            if (generated.TryGetValue(id, out var cached)) return cached;
            int cut = id.LastIndexOf('-') + 1;
            if (!int.TryParse(id.AsSpan(cut), out int code) ||
                !(id.Contains("-cloth-", StringComparison.Ordinal) ? ForceColors.IsRgb(code) :
                    id.Contains("-glyph-", StringComparison.Ordinal) && FlagLetter.IsDynamic(code)) ||
                !source.TryGetValue(id[..cut] + "0", out var template)) return null;
            string[] Frames(string[] frames) => frames.Select(frame => id + frame[template.Id.Length..]).ToArray();
            return generated.GetOrAdd(id, template with
            {
                Id = id, Frames = Frames(template.Frames),
                SeasonFrames = template.SeasonFrames.ToDictionary(p => p.Key, p => Frames(p.Value)),
            });
        });
    }

    public static int GlyphInk(int color)
    {
        if (ForceColors.IsRgb(color))
        {
            int rgb = ForceColors.Rgb(color);
            int r = rgb >> 16, g = rgb >> 8 & 255, b = rgb & 255;
            return .26 * r * r + .64 * g * g + .1 * b * b >= 135 * 135 ? 1 : 0;
        }
        return color is 3 or 6 or 7 or 8 or 11 or 16 or 18 or 21 or 22 or 23 or 24 or
        26 or 27 or 29 or 31 or 33 or 38 or 39 or 40 or 46 or 49 or 50 ? 1 : 0;
    }

    public static IEnumerable<string> Layers(int direction, int color, int glyph)
    {
        yield return $"unit-flag-{direction}-pole-back";
        yield return $"unit-flag-{direction}-cloth-{color}";
        if (glyph >= 0) yield return $"unit-flag-{direction}-glyph-{GlyphInk(color)}-{glyph}";
        yield return $"unit-flag-{direction}-pole-front";
    }
}
