using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using San9.Content.Scenarios;
using San9.Content.Images;
using San9.Core.Domain;

namespace San9.Importer.San9PkTc101.Interface;

/// <summary>Resolves scenario illustrations to the source catalog; never decodes or writes an image.</summary>
public static class InformationArtCompiler
{
    internal static Dictionary<string, string> WithPortraits(Dictionary<string, string> common,
        IReadOnlyList<San9ScenarioPersonRecord> people, ScenarioInitialState scenario, PortraitDefinition[] portraits)
    {
        var roles = new Dictionary<string, string>(common);
        foreach (var person in scenario.Officers)
        {
            int portrait = people[person.State.Id].PortraitResourceCode;
            string image = portraits.Single(p => p.Id == portrait).Image.Id;
            roles.Add($"information-person-{person.State.Id}", image);
            roles.Add($"catalog-person-{person.State.Id}", image);
        }
        return roles;
    }

    internal static Dictionary<string, string> CompileShared(byte[] executable, IEnumerable<FacilityRule> facilities,
        FormationCatalogDefinition[] formations, TextureLibrary library)
    {
        Dictionary<string,string> roles = [];
        string Image(string archive, int index, int palette = 0) => library.Archives.Single(a => a.Id == archive)
            .Variants.Single(v => v.ImageIndex == index && v.PaletteIndex == (archive == "g_still" ? index : palette)).Image.Id;
        // RE-0111: image-control mode 2 code 26 resolves to G_Still 71.
        roles.Add("personnel-city-transfer",Image("g_still",71));
        // RE-0182: surrender result mode2 code19 resolves to G_Still64.
        roles.Add("diplomacy-eliminated",Image("g_still",64));
        roles.Add("event-founded",Image("g_still",65));
        roles.Add("event-consolidation",Image("g_stilpk",0));
        // RE-0149: mode 2 codes 36..39 select PK stills 9..12 with matching palettes.
        foreach (var (index, role) in TrainingPresentationCompiler.Illustrations.Index())
            roles.Add(role, Image("g_stilpk", 9 + index, 9 + index));
        roles.Add("event-court",Image("g_still",68));
        roles.Add("capture-settlement",Image("g_still",69));
        roles.Add("capture-fortification",Image("g_still",70));
        roles.Add("event-visit",Image("g_still",57));
        roles.Add("event-alliance-victory",Image("g_still",67));
        // RE-0137: 0x423B10 resolves fixed-building illustrations through 0x653210.
        int[] workImages = [276, 281, 282, 277, 278, 279, 274, 275, 272, 273, 280];
        foreach (var facility in facilities.Where(f => f.Buildable))
            roles.Add($"catalog-facility-{facility.Id}", Image("g_still", workImages[facility.Id-6]));
        using var pe = new PEReader(new MemoryStream(executable));
        int Int(int address) => BinaryPrimitives.ReadInt32LittleEndian(pe.GetSectionData(address - 0x400000).GetContent(0, 4).AsSpan());
        // RE-0177: the board and the catalog preview have independent source mappings.
        foreach (var formation in formations)
        {
            int diagram = Int(0x622D68 + formation.Id * 4) - 915;
            roles.Add($"formation-diagram-{formation.Id}", Image("g_jinkei", diagram));
            roles.Add($"formation-available-{formation.Id}", Image("g_jinkei", diagram is 48 or 49 ? diagram : diagram + 1));
        }
        // These authored 120x120 thumbnails include the slot highlights and grid.
        roles.Add("catalog-formation-frame", Image("g_common", 301, 37));
        foreach (var (table, count) in new[] { (0x66B460, 12), (0x66B43C, 4) })
        {
            for (int i = 0; i < count; i++)
            {
                int formation = Int(table + i * 8 + 4);
                if (formations.Any(f => f.Id == formation))
                    roles.Add($"catalog-formation-{formation}", Image("g_jinkei", Int(table + i * 8) - 915));
            }
        }
        foreach (var (role, index, palette) in new[] { ("formation-member", 51, 1), ("formation-commander", 52, 1),
            ("formation-panel-deployment", 65, 3), ("formation-panel-detail", 67, 3) })
            roles.Add(role, library.Archives.Single(a => a.Id == "g_jinkei").Variants.Single(v => v.ImageIndex == index && v.PaletteIndex == palette).Image.Id);
        return roles;
    }
}
