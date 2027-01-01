using San9.Content.Maps;

namespace San9.Importer.San9PkTc101.Tests;

public sealed class MapUnitCompilerTests
{
    [Fact]
    public void AppearanceReusesCavalryCentralLayoutsWhilePreservingOrdinaryEscortsAcrossAllScales()
    {
        var formations = Compile();
        var bindings = MapUnitCompiler.CompileFormationAppearance();
        var preset = (new MapUnitCatalog([], formations, [], -1) { FormationAppearance = bindings })
            .WithFormationAppearance().Formations.Take(8).ToArray();
        Assert.Equal(Enumerable.Range(0, 8), preset.Select(f => f.FormationId));
        Assert.Equal(new[] { 2, 1, 7, 5, 8, 9, 0, 3 }.Select(b => $"unit-body-{b}"), preset.Select(f => f.Layouts[0].Members[0].BodyId));
        foreach (var formation in preset)
        {
            bool cavalry = formation.FormationId is 2 or 3;
            Assert.Equal(cavalry ? [5, 13, 17, 21, 29, 41, 49] : new[] { 5, 17, 21, 29, 37, 45, 53 },
                formation.Layouts.Select(l => l.Members.Length));
            for (int scale = 0; scale < 7; scale++)
            {
                var after = formation.Layouts[scale];
                var central = after.Members.Where(m => m.Group == 0).ToArray();
                var template = formations[cavalry ? 16 : formation.FormationId].Layouts[scale].Members.Where(m => m.Group == 0);
                Assert.Equal(template.Select(m => m with { BodyId = central[0].BodyId }), central);
            }
        }
    }
    [Theory]
    [InlineData(0, 5016)]
    [InlineData(3, 5136)]
    [InlineData(16, -1)]
    public void ConstructionUsesItsOwnBodyRowAndPreservesUnsupportedBodies(int body, int resource)
    {
        var resources = MapUnitCompiler.CompileConstructionResources(address =>
            address == 0x664a40 + 4 * (20 + body) ? resource : throw new InvalidOperationException(), body);
        Assert.Equal(resource < 0 ? [] : Enumerable.Range(resource, 8), resources);
    }
    [Fact]
    public void StoneRecipesKeepBodyStartupAndProjectileLaunchAsSeparateTimings()
    {
        Assert.Equal([0, 100, 200, 300, 400], MapUnitCompiler.CompileAttackTimings(13).Select(t => t.BodyDelayMilliseconds));
        Assert.Equal([500, 600, 700, 800, 900], MapUnitCompiler.CompileAttackTimings(13).Select(t => t.ProjectileDelayMilliseconds));
        Assert.Equal(new MapAttackTiming(0, 0), Assert.Single(MapUnitCompiler.CompileAttackTimings(19)));
    }
    [Theory]
    [InlineData(16, 0x660e68, 0x660e48)]
    [InlineData(17, 0x660e08, 0x660de8)]
    [InlineData(18, 0x660da8, 0x660d88)]
    [InlineData(19, 0x660d48, 0x660d28)]
    public void NavalFlagsDecodeEachDirectionAndKeepTheSecondFlagAndDepth(int body, int position, int depth)
    {
        Dictionary<int, int> data = [];
        for (int d = 0; d < 8; d++)
        {
            data[position + d * 8] = -45 + d;
            data[position + d * 8 + 4] = -42 - d;
            data[depth + d * 4] = 1;
            if (body != 19) continue;
            data[0x660ce8 + d * 8] = -16 + d;
            data[0x660cec + d * 8] = -93 + d;
            data[0x660cc4 + d * 4] = -1;
        }
        var flags = MapUnitCompiler.CompileFlags(a => data[a], body);
        Assert.Equal(8, flags.Length);
        for (int d = 0; d < 8; d++)
        {
            Assert.Equal(body == 19 ? 2 : 1, flags[d].Length);
            Assert.Equal(new(-45 + d, -42 - d, 1), flags[d][0]);
            if (body == 19) Assert.Equal(new(-16 + d, -93 + d, -1), flags[d][1]);
        }
    }

    [Fact]
    public void OtherBodiesUseTheSourceFlagCanvasInsteadOfTheBodySize()
    {
        var flags = MapUnitCompiler.CompileFlags(a => a == 0x64bb58 ? 68 : a == 0x64bb5c ? 52 : throw new InvalidOperationException(), 14);
        Assert.All(flags, f => Assert.Equal(new MapUnitFlagPlacement(-34, -68, 0), Assert.Single(f)));
    }

    private static MapUnitFormation[] Compile()
    {
        Dictionary<int, int> data = [], pointers = [];
        int[] thresholds = [6000, 12000, 20000, 30000, 40000, 50000];
        for (int i = 0; i < thresholds.Length; i++) data[0x656c78 + i * 4] = thresholds[i];
        for (int body = 0; body < 20; body++) data[0x6609d0 + body * 4] = body >= 10 ? 2 : body is >= 5 and <= 7 ? 1 : 0;
        int[] primaryBodies = [0, 0, 0, 0, 0, 0, 0, 0, 14, 12, 13, 10, 0, 0, 0, 4, 7, 6, 1, 2, 16, 17, 18, 19, 16, 16, 17, 0];
        for (int id = 0; id < primaryBodies.Length; id++) data[0x663d98 + id * 4] = primaryBodies[id];
        for (int body = 0; body < 20; body++) data[0x66596c + body * 8] = -50 - body;
        int[] center = [1, 5, 5, 9, 9, 9, 9], outer = [1, 3, 4, 5, 7, 9, 11];
        int[] secondaryCenter = [1, 1, 1, 1, 1, 5, 5], secondaryOuter = [1, 1, 2, 2, 2, 3, 3];
        int[] largeOuter = [1, 1, 2, 5, 7, 9, 11];
        int[] effect = [0, 1, 1, 2, 2, 3, 3];
        for (int scale = 0; scale < 7; scale++)
        {
            data[0x616078 + scale * 12] = 5646 + effect[scale];
            data[0x61607c + scale * 12] = -40 - effect[scale];
            data[0x616080 + scale * 12] = -50 - effect[scale];
            for (int category = 0; category < 3; category++)
            {
                int row = scale * 3 + category;
                data[0x660a20 + row * 8] = category switch { 0 => center[scale], 1 => secondaryCenter[scale], _ => 1 };
                data[0x660a24 + row * 8] = category switch { 0 => outer[scale], 1 => secondaryOuter[scale], _ => largeOuter[scale] };
                int groups = 0x700000 + row * 32;
                data[0x660c70 + row * 4] = groups;
                for (int group = 0; group < 5; group++)
                {
                    int points = 0x800000 + row * 1024 + group * 128;
                    pointers[groups + group * 4] = points;
                    for (int i = 0; i < 12; i++)
                    {
                        pointers[points + i * 8] = category * 100 + group * 10 + i;
                        pointers[points + i * 8 + 4] = -scale - i;
                    }
                }
            }
        }
        var bodies = Enumerable.Range(0, 20).Select(i => new MapUnitBody($"body-{i}", [], 0, 0)).ToArray();
        return MapUnitCompiler.CompileFormations(a => data[a], a => pointers[a], bodies, ["small", "medium", "large", "largest"]);
    }

    [Fact]
    public void OrdinaryLayoutsKeepAllSevenSourceScalesAndSharedEffects()
    {
        var formations = Compile();
        var layouts = formations[0].Layouts;
        Assert.Equal(new uint[] { 1, 6000, 12000, 20000, 30000, 40000, 50000 }, layouts.Select(l => l.MinimumSoldiers));
        Assert.Equal(new[] { 5, 17, 21, 29, 37, 45, 53 }, layouts.Select(l => l.Members.Length));
        Assert.Equal(new[] { "small", "medium", "medium", "large", "large", "largest", "largest" }, layouts.Select(l => l.Influence.ClipId));
        Assert.Equal(new MapUnitMember("body-0", 24, -7) { Group = 2, Index = 4 }, layouts[3].Members[18]);
        for (int id = 1; id < 8; id++)
            for (int scale = 0; scale < 7; scale++)
                Assert.Equal(layouts[scale].Members, formations[id].Layouts[scale].Members);
    }

    [Fact]
    public void SiegeEscortsUseLargeBodyLayoutAndShipsOnlyHaveTheCentralGroup()
    {
        var formations = Compile();
        var siege = formations[8].Layouts[2];
        Assert.Equal(9, siege.Members.Length);
        Assert.Equal(new MapUnitMember("body-14", 200, -2), siege.Members[0]);
        Assert.Equal(new MapUnitMember("body-0", 210, -2) { Group = 1 }, siege.Members[1]);
        foreach (int id in new[] { 8, 9, 10, 11 })
        {
            Assert.Equal(new[] { 4, 4, 8, 20, 28, 36, 44 },
                formations[id].Layouts.Select(l => l.Members.Count(m => m.BodyId == "body-0")));
            Assert.All(formations[id].Layouts, l => Assert.Single(l.Members, m => m.BodyId != "body-0"));
        }
        var ship = Assert.Single(formations[22].Layouts);
        Assert.Equal(1u, ship.MinimumSoldiers);
        Assert.Single(ship.Members);
        Assert.Equal("large", ship.Influence.ClipId);
        Assert.Equal(-4, ship.Members[0].Y);
        foreach (int id in Enumerable.Range(20, 7))
            Assert.Single(Assert.Single(formations[id].Layouts).Members);
    }

    [Fact]
    public void SecondaryCategoryBodiesUseTheirOwnCountsAndOffsetsAcrossAllScales()
    {
        var formations = Compile();
        foreach (int id in new[] { 16, 17 })
        {
            var layouts = formations[id].Layouts;
            Assert.Equal(new[] { 5, 5, 9, 9, 9, 17, 17 }, layouts.Select(l => l.Members.Length));
            string body = id == 16 ? "body-7" : "body-6";
            Assert.All(layouts.SelectMany(l => l.Members), m => Assert.Equal(body, m.BodyId));
            Assert.Equal(new MapUnitMember(body, 100, -2), layouts[2].Members[0]);
            Assert.Equal(new MapUnitMember(body, 110, -2) { Group = 1 }, layouts[2].Members[1]);
            Assert.Equal(new MapUnitMember(body, 104, -9) { Index = 4 }, layouts[5].Members[4]);
        }
    }
}
