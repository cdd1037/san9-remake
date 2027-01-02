using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Text;

namespace San9.Importer.San9PkTc101.Interface;

public static class ScenarioSelectionPresentationCompiler
{
    public static ScenarioSelectionPresentation Compile(byte[] executable, TextureLibrary library, TextCatalog text,
        IEnumerable<San9ScenarioHeader> headers, OpeningMapDefinition map) =>
        Compile(executable, library, id => text.Messages[$"messages.{id}"], headers, map);

    internal static ScenarioSelectionPresentation Compile(byte[] executable, TextureLibrary library,
        Func<int, MessageDefinition> message, IEnumerable<San9ScenarioHeader> headers, OpeningMapDefinition map)
    {
        string Asset(string archive, int image) => library.Archives.Single(a => a.Id == archive)
            .Variants.Single(v => v.ImageIndex == image).Image.Id;
        StartMenuSprite Start(int image, int x, int y, int columns = 1) => new(Asset("g_start", image), x, y, columns);
        StartMenuSprite Selection(int image, int x, int y) => new(Asset("g_start2", image), x, y);
        string Message(int id) => MessageMarkup.Static(message(id).Nodes);
        var entries = CompileEntries(headers, message);
        return new("选择剧本", Message(8067), "返回",
            [Start(39, 448, 48), Start(38, 448, 48), new(Asset("g_strtpk", 2), 0, 0), Start(20, 0, 640)],
            map, Selection(69, 552, 432),
            Selection(70, 0, 120), Asset("g_start2", 71), Selection(72, 512, 96), Start(26, 856, 672, 4),
            Enumerable.Range(0, 10).Select(i => Start(27 + i, 0, 180 + 42 * i, 4)).ToArray(),
            [new("historical", "一般", Message(8068), new(36, 120)), new("fictional", "if", Message(8069), new(206, 120))], entries)
        {
            Preview = OpeningMapCompiler.Preview(executable, map, Selection(67, 456, 136), Selection(68, 344, 214)),
            Forces = new([Start(39, 448, 48), Start(38, 448, 48), new(Asset("g_strtpk", 2), 0, 0), Start(21, 0, 640), Selection(73, 496, 128)],
                Selection(74, 0, 96), Selection(52, 504, 240), Start(27, 0, 180, 4), Start(25, 744, 672, 4), Start(26, 856, 672, 4))
            {
                JoinForcePrompt = Message(7512),
                CreateForces = Start(29, 0, 264, 4), DeployOfficers = Start(31, 0, 348, 4), CancelDeployment = Start(32, 0, 390, 4),
                NewForces = new([Start(38, 448, 48), new(Asset("g_strtpk", 2), 0, 0), Start(21, 0, 640)],
                    Enumerable.Range(0, 8).Select(i =>
                    {
                        int x = 532 * (i / 4), y = 140 * (i % 4);
                        return new NewForceSlotPresentation(new(Asset("g_start2", 4), x + 74, y + 87, 4),
                            new(Asset("g_start2", 5), x + 74, y + 127, 4), new(Asset("g_start2", 6), x + 74, y + 167, 4),
                            Selection(7, x + 320, y + 82), new(x + 58, y + 78), new(x + 166, y + 102), new(x + 166, y + 142), new(x + 353, y + 103));
                    }).ToArray(), Start(25, 744, 672, 4), Start(26, 856, 672, 4)),
                MapSkin = ForceSelectionSkinCompiler.Compile(library)
            },
            Settings = OpeningSettingsPresentationCompiler.Compile(library)
        };
    }

    internal const int ScenarioCount = 20;
    internal static string Category(int id) => id < 10 ? "historical" : "fictional";

    internal static ScenarioPreviewEntry[] CompileEntries(IEnumerable<San9ScenarioHeader> headers, TextCatalog text) =>
        CompileEntries(headers, id => text.Messages[$"messages.{id}"]);

    private static ScenarioPreviewEntry[] CompileEntries(IEnumerable<San9ScenarioHeader> headers, Func<int, MessageDefinition> message) =>
        headers.OrderBy(h => h.ScenarioId).Select(header => CompileEntry(header, message)).ToArray();

    internal static ScenarioPreviewEntry CompileEntry(San9ScenarioHeader header, Func<int, MessageDefinition> message)
    {
        string Message(int id) => MessageMarkup.Static(message(id).Nodes);
        if (header.ScenarioId >= ScenarioCount) throw new InvalidDataException("Unsupported TC101 scenario preview identity.");
        return new ScenarioPreviewEntry(header.ScenarioId.ToString(System.Globalization.CultureInfo.InvariantCulture), Category(header.ScenarioId),
            header.StartDate.Year, header.StartDate.Month, MessageMarkup.Plain(Message(2 * header.ScenarioId)), Message(2 * header.ScenarioId + 1),
            header.CityForceColorCodes.Select((color, city) => (color, city)).Where(c => c.color < 50)
                .ToDictionary(c => c.city, c => $"color-{c.color}"));
    }
}
