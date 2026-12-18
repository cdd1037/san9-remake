using System.Buffers.Binary;
using System.Text;
using San9.Content.Media;
using San9.Content.Packages;
using San9.Importer.San9PkTc101.Packages;

namespace San9.Importer.San9PkTc101.Tests;

public sealed class OriginalMediaImportTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("media-import-").FullName;
    private string Output => Path.Combine(root, "output");
    private const string Logical = "shared/music/title.ogg";
    private const string Physical = "shared/music/title.wma";

    public OriginalMediaImportTests()
    {
        foreach (string name in new[] { "BGM", "SE", "MOVIE" }) Directory.CreateDirectory(Path.Combine(root, name));
    }

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task MusicRejectsBrokenReplacementsAndRepairsMissingTargets()
    {
        string source = Path.Combine(root, "BGM", "BGM_01.WMA");
        string installed = PackageFiles.Resolve(Output, Physical);
        byte[] valid = Music();
        File.WriteAllBytes(source, valid);
        await AudioLibraryImporter.ImportAsync(root, Output);
        Assert.Equal(Physical, AudioCatalogFiles.Read(Output, AudioCatalog.MusicPath).Bindings[Logical]);
        foreach (byte[] broken in new[] { valid[..232], valid[..^1], Music(count: 2), Music(count: 0) })
        {
            File.WriteAllBytes(source, broken);
            await Assert.ThrowsAsync<InvalidDataException>(() => AudioLibraryImporter.ImportAsync(root, Output));
            Assert.Equal(valid, File.ReadAllBytes(installed));
        }
        File.Delete(installed);
        File.WriteAllBytes(source, valid);
        await AudioLibraryImporter.ImportAsync(root, Output);
        Assert.Equal(valid, File.ReadAllBytes(installed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedMusicRetiresOnlyUnsharedWma(bool shared)
    {
        string source = Path.Combine(root, "BGM", "BGM_01.WMA");
        File.WriteAllBytes(source, Music());
        await AudioLibraryImporter.ImportAsync(root, Output);
        if (shared)
        {
            var catalog = AudioCatalogFiles.Read(Output, AudioCatalog.MusicPath);
            catalog.Bindings.Add("custom/alias.ogg", Physical);
            await AudioCatalogFiles.WriteAsync(Output, AudioCatalog.MusicPath, catalog);
        }
        File.Delete(source);
        File.WriteAllBytes(Path.ChangeExtension(source, ".ogg"), [.. "OggS"u8, .. new byte[8]]);
        await AudioLibraryImporter.ImportAsync(root, Output);
        var updated = AudioCatalogFiles.Read(Output, AudioCatalog.MusicPath);
        Assert.Contains(Logical, updated.Files);
        Assert.DoesNotContain(Logical, updated.Bindings.Keys);
        Assert.Equal(shared, updated.Files.Contains(Physical));
        if (!shared)
        {
            File.Delete(PackageFiles.Resolve(Output, Physical));
            await AudioLibraryImporter.ImportAsync(root, Output);
        }
    }

    [Fact]
    public async Task UnsupportedWmaEffectDoesNotShadowSupportedSibling()
    {
        File.WriteAllBytes(Path.Combine(root, "SE", "SE_A000.WMA"), Music());
        File.WriteAllBytes(Path.Combine(root, "SE", "SE_A000.wav"), "RIFF0000WAVE"u8.ToArray());
        await AudioLibraryImporter.ImportAsync(root, Output, AudioLibraryGroup.Effects);
        Assert.Equal("shared/sound-effects/infantry-attack-1.wav",
            Assert.Single(AudioCatalogFiles.Read(Output, AudioCatalog.EffectsPath).Files));
    }

    [Fact]
    public async Task EventGroupCopiesEndingAndRepairsItWithoutStartupMovies()
    {
        byte[] valid = Movie();
        for (int index = 0; index < 14; index++)
            File.WriteAllBytes(Path.Combine(root, "MOVIE", $"Event{index:D2}.mpg"), valid);
        File.WriteAllBytes(Path.Combine(root, "MOVIE", "ed_pk.mpg"), valid);
        await MovieLibraryImporter.ImportAsync(root, Output, MovieLibraryGroup.Events);
        var catalog = await MovieCatalogFiles.LoadAsync(Output);
        Assert.Equal(15, catalog.Movies.Count);
        Assert.Equal("shared/movies/ending.avi", catalog.Movies[MovieCatalog.EndingRole]);
        string target = PackageFiles.Resolve(Output, catalog.Movies[MovieCatalog.EndingRole]);
        File.Delete(target);
        await MovieLibraryImporter.ImportAsync(root, Output, MovieLibraryGroup.Events);
        Assert.Equal(valid, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task MoviesValidateBeforeOverwriteAndRepairMultipleBrokenTargets()
    {
        string source = Path.Combine(root, "MOVIE", "theme.mpg");
        byte[] valid = Movie();
        File.WriteAllBytes(source, valid);
        File.WriteAllBytes(Path.Combine(root, "MOVIE", "op_pk.mpg"), valid);
        await MovieLibraryImporter.ImportAsync(root, Output, MovieLibraryGroup.Startup);
        var catalog = await MovieCatalogFiles.LoadAsync(Output);
        string target = PackageFiles.Resolve(Output, catalog.Movies[MovieCatalog.StartupThemeRole]);
        Assert.Single(new AviMovie(target).Frames);
        foreach (byte[] broken in new[] { new byte[12], Movie(data: false), Movie(video: false), Movie(audio: false) })
        {
            File.WriteAllBytes(source, broken);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                MovieLibraryImporter.ImportAsync(root, Output, MovieLibraryGroup.Startup));
            Assert.Equal(valid, File.ReadAllBytes(target));
        }
        File.WriteAllBytes(source, valid);
        File.WriteAllBytes(target, new byte[12]);
        File.Delete(PackageFiles.Resolve(Output, catalog.Movies[MovieCatalog.StartupOpeningRole]));
        await MovieLibraryImporter.ImportAsync(root, Output, MovieLibraryGroup.Startup);
        Assert.Equal(2, (await MovieCatalogFiles.LoadAsync(Output)).Movies.Count);
        Assert.Equal(valid, File.ReadAllBytes(target));
    }

    // Minimal container structures only. Payloads are deliberately not decodable.
    private static byte[] Music(int count = 1)
    {
        const int header = 30 + 96 + 106;
        byte[] file = new byte[header + 50 + 7460];
        void Object(int offset, string guid, int size)
        {
            new Guid(guid).TryWriteBytes(file.AsSpan(offset));
            BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(offset + 16), size);
        }
        Object(0, "75b22630-668e-11cf-a6d9-00aa0062ce6c", header);
        Object(30, "8cabdca1-a947-11cf-8ee4-00c00c205365", 96);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(30 + 24 + 68), 7460);
        Object(126, "b7dc0791-a9b7-11cf-8ee6-00c00c205365", 106);
        new Guid("f8699e40-5b4d-11cf-a8fd-00805f5c442b").TryWriteBytes(file.AsSpan(150));
        byte[] format = [0x61, 1, 2, 0, 0x44, 0xac, 0, 0, 0x22, 0x4e, 0, 0, 7, 0x1d, 16, 0, 10, 0];
        format.CopyTo(file, 204);
        file[226] = 15;
        Object(header, "75b22636-668e-11cf-a6d9-00aa0062ce6c", 50 + 7460);
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(header + 40), count);
        byte[] packet = [0x82, 0, 0, 8, 0x5d, 2, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 8, 7, 0x1d];
        packet.CopyTo(file, header + 50);
        return file;
    }

    private static byte[] Movie(bool data = true, bool video = true, bool audio = true)
    {
        static byte[] Chunk(string tag, byte[] body)
        {
            byte[] bytes = new byte[8 + body.Length + (body.Length & 1)];
            Encoding.ASCII.GetBytes(tag, bytes);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), body.Length);
            body.CopyTo(bytes, 8);
            return bytes;
        }
        byte[] info = [.. "vids"u8, .. new byte[16], 1, 0, 0, 0, 30, 0, 0, 0];
        byte[] format = [40, 0, 0, 0, 128, 2, 0, 0, 224, 1, 0, 0, 1, 0, 24, 0,
            .. "WMV3"u8, .. new byte[20], 0x4f, 0xf1, 0x0a, 1];
        var picture = Chunk("LIST", [.. "strl"u8, .. Chunk("strh", info), .. Chunk("strf", format)]);
        var sound = Chunk("LIST", [.. "strl"u8, .. Chunk("strh", [.. "auds"u8, .. new byte[24]]), .. Chunk("strf", [0x55, 0])]);
        var header = Chunk("LIST", [.. "hdrl"u8, .. picture, .. sound]);
        var record = Chunk("LIST", [.. "rec "u8, .. Chunk("00dc", video ? [1] : []), .. Chunk("01wb", audio ? [1] : [])]);
        byte[] body = data ? Chunk("LIST", [.. "movi"u8, .. record]) : [];
        return Chunk("RIFF", [.. "AVI "u8, .. header, .. body]);
    }
}
