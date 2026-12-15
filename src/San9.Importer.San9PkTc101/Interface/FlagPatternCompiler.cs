using System.Buffers.Binary;
using San9.Content.Interface;
using San9.Importer.San9PkTc101.Images;
using San9.Importer.San9PkTc101.Scenarios;
using San9.Importer.San9PkTc101.Text;
using static San9.Content.Interface.FlagPattern;

namespace San9.Importer.San9PkTc101.Interface;

internal static class FlagPatternCompiler
{
    // Visual grouping from the TC101 sheets. This is a remake convention, not a gameplay flag.
    private static readonly int[] Gold = [0,1,2,6,8,12,13,14,15,17,18,25,26,34,35,36,37,40,41,42,43,44];

    public static FlagPattern Compile(byte[] exe, Func<string, byte[]> read, Dictionary<int, int> bindings)
    {
        int Int(int offset) => BinaryPrimitives.ReadInt32LittleEndian(exe.AsSpan(offset));
        var cloth = IndexedImageArchive.ReadCombined(read("G_Flag.s9"), 4, 52);
        var samples = Enumerable.Range(0, 50).Select(i => IndexedImageArchive.Decode(cloth.Images[i + 1],
            cloth.Palettes[bindings[492 + i] - 285], true, false).Pixels).ToArray();
        byte[] shade = new byte[Area], trim = new byte[Area * 3];
        var reference = samples[0];
        for (int i = 0; i < Area; i++)
        {
            int k = i * 4;
            if (reference[k + 3] != 0 && reference[k] > 40 && reference[k] > reference[k + 2] + 12 &&
                reference[k + 1] >= reference[k + 2] + 8)
                reference.AsSpan(k, 3).CopyTo(trim.AsSpan(3 * i));
        }
        static double Light(byte[] pixels, int i)
        {
            int k = 4 * i;
            double r = pixels[k], g = pixels[k + 1], b = pixels[k + 2];
            return Math.Sqrt(.26 * r * r + .64 * g * g + .10 * b * b);
        }
        // Normalize each fabric independently before taking the median. Exclude trim from cloth lighting.
        var levels = samples.Select(p =>
        {
            var values = Enumerable.Range(0, Area).Where(i => p[4 * i + 3] != 0 && trim[3 * i] == 0)
                .Select(i => Light(p, i)).Order().ToArray();
            return values[values.Length / 2];
        }).ToArray();
        var sources = Enumerable.Range(0, samples.Length).Where(i => levels[i] is > 54 and < 218).ToArray();
        double[] ratios = new double[sources.Length];
        for (int i = 0; i < Area; i++)
        {
            if (reference[i * 4 + 3] == 0) continue;
            int count = 0;
            foreach (int c in sources)
                if (samples[c][4 * i + 3] != 0 && (trim[3 * i] == 0 || !Gold.Contains(c)))
                    ratios[count++] = Light(samples[c], i) / levels[c];
            Array.Sort(ratios, 0, count);
            shade[i] = (byte)Math.Clamp(Math.Round(128 * (count == 0 ? .38 : ratios[count / 2])), 1, 255);
        }

        var directions = Enumerable.Range(0, Rows)
            .Select(d => new FlagDirection(Int(0x24a368 + d * 8), Int(0x24a36c + d * 8))).ToArray();
        using var names = new ScenarioTextReader(read("M_MsgPK.s9"), exe);
        using var stream = new MemoryStream(read("D_Sce001.S9"));
        var people = San9ScenarioPersonArchive.ReadKnownRecords(stream);
        Dictionary<int, string> Letters(Func<int, string> surname, string commander)
        {
            var catalog = OfficerFlagCatalogCompiler.Compile(people, surname);
            var result = catalog.Surnames.GroupBy(p => p.Value).Where(g => g.Count() == 1)
                .ToDictionary(g => g.Key, g => g.Single().Key);
            result[0] = commander;
            return result;
        }
        var dyes = Enumerable.Range(0, samples.Length).ToDictionary(c => c, c =>
        {
            // Match shade percentiles, not coordinates. Keep the color of highlights and shadows
            // without baking the 32 individual frames into each preset.
            var fabric = samples[c];
            var points = Enumerable.Range(0, Area).Where(i => shade[i] > 0 && fabric[i * 4 + 3] > 0 &&
                (!Gold.Contains(c) || trim[3 * i] == 0)).ToArray();
            var levels = points.Select(i => shade[i]).Order().ToArray();
            // The keyed outer fringe has gray antialiasing and traces of trim.
            // Sample interior pixels for the dye color and keep the full mask for silhouette and shading.
            var byLight = points.Where(i => i % Width is > 0 and < Width - 1 &&
                i / Stride % Height is > 0 and < Height - 1 &&
                shade[i - 1] > 0 && shade[i + 1] > 0 && shade[i - Stride] > 0 && shade[i + Stride] > 0 &&
                (!Gold.Contains(c) || trim[3 * (i - Stride)] == 0 && trim[3 * (i + Stride)] == 0))
                .OrderBy(i => Light(fabric, i)).ToArray();
            if (byLight.Length == 0) throw new InvalidDataException($"Missing flag fabric for color {c}.");
            var ramp = new byte[3 * DyeSteps];
            for (int step = 0; step < DyeSteps; step++)
            {
                int rank = Array.FindIndex(levels, v => v >= (step + .5) * 256 / DyeSteps);
                int center = rank < 0 ? byLight.Length : rank * byLight.Length / levels.Length;
                int radius = Math.Max(1, byLight.Length / 30);
                int start = Math.Max(0, center - radius), end = Math.Min(center + radius, byLight.Length);
                for (int channel = 0; channel < 3; channel++)
                    ramp[3 * step + channel] = byLight[start..end].Select(i => fabric[4 * i + channel])
                        .Order().ElementAt((end - start) / 2);
            }
            return ramp;
        });
        return new(shade, trim, directions, Gold, Letters(names.FlagSurname, "帥"))
        {
            Dyes = dyes, SimplifiedLetters = Letters(names.Surname, "帅")
        };
    }
}
