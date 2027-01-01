using San9.Importer.San9PkTc101;
using San9.Importer.San9PkTc101.Packages;

namespace San9.Importer.San9PkTc101.Tests;

public sealed class San9PkTc101DetectorTests
{
    [Fact]
    public async Task DetectAsync_RejectsUnexpectedSizeWithoutGuessing()
    {
        await using MemoryStream stream = new([0x4D, 0x5A]);

        SourceDetectionResult result = await San9PkTc101Detector.DetectAsync(stream, stream.Length);

        Assert.False(result.IsMatch);
        Assert.Empty(result.Sha256);
        Assert.Contains("size", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DetectAsync_AcceptsExpectedSizeWithDifferentHash()
    {
        await using MemoryStream stream = new(new byte[San9PkTc101Detector.ExpectedSize]);

        SourceDetectionResult result = await San9PkTc101Detector.DetectAsync(stream, stream.Length);

        Assert.True(result.IsMatch);
        Assert.Equal(San9PkTc101Detector.ExpectedSize, result.Size);
        Assert.Equal(64, result.Sha256.Length);
        Assert.Contains("SHA-256", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SteamDirectoryUsesItsOwnExecutableAndSectionOffsets()
    {
        string root = Directory.CreateTempSubdirectory("san9-steam-").FullName;
        try
        {
            var image = new byte[San9PkTc101Detector.SteamSize];
            image[0x220408] = 17; // tactic link in .rdata
            image[0x267000] = 23; // treasure preference in .data
            await File.WriteAllBytesAsync(Path.Combine(root, "San9WPK.exe"), image);

            var source = await San9ImportSource.OpenAsync(root, CancellationToken.None);
            Assert.Equal(17, ExecutableTables.ReadFileInt32(source.Executable, 0x20f940));
            Assert.Equal(23, ExecutableTables.ReadFileInt32(source.Executable, 0x255860));
            Assert.Throws<InvalidDataException>(() => ExecutableTables.ReadFileInt32(source.Executable, 0x11a4e0));

            await File.WriteAllBytesAsync(Path.Combine(root, "San9PK.exe"), new byte[San9PkTc101Detector.ExpectedSize]);
            Assert.Equal("San9PK.exe", Path.GetFileName(new San9SourceDirectory(root).Executable));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void SteamDiscoveryUsesManifestInAdditionalLibraryAndSkipsIncompleteInstallations()
    {
        string root = Directory.CreateTempSubdirectory("san9-libraries-").FullName;
        try
        {
            string index = Directory.CreateDirectory(Path.Combine(root, "steamapps")).FullName;
            string library = Path.Combine(root, "游戏 Steam");
            string apps = Path.Combine(library, "steamapps");
            string game = Directory.CreateDirectory(Path.Combine(apps, "common", "CustomFolder")).FullName;
            string Escape(string path) => path.Replace(@"\", @"\\");
            File.WriteAllText(Path.Combine(index, "libraryfolders.vdf"),
                $"\"path\" \"{Escape(root)}\"\n\"path\" \"{Escape(library)}\"", System.Text.Encoding.UTF8);
            File.WriteAllText(Path.Combine(apps, "appmanifest_628050.acf"),
                "\"appid\" \"628050\"\n\"installdir\" \"CustomFolder\"", System.Text.Encoding.UTF8);
            using (var exe = File.Create(Path.Combine(game, "San9WPK.exe"))) exe.SetLength(San9PkTc101Detector.SteamSize);
            File.WriteAllBytes(Path.Combine(game, "M_MsgPK.s9"), []);
            File.WriteAllBytes(Path.Combine(game, "G_Common.s9"), []);
            Assert.Null(SteamGameLocator.FindInSteamRoot(root));
            File.WriteAllBytes(Path.Combine(game, "D_Sce001.S9"), []);
            Assert.Equal(game, SteamGameLocator.FindInSteamRoot(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task WorldRebuildRejectsUnexpectedExecutableSizeBeforeReadingPackages()
    {
        string root = Path.Combine(Path.GetTempPath(), "san9-world-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(root, "San9PK.exe"), new byte[San9PkTc101Detector.ExpectedSize - 1]);
            string output = Path.Combine(root, "output");
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => ScenarioWorldImporter.RebuildAsync(root, output));
            Assert.Contains("size", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(output));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
