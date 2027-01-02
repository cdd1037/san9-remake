using System.Security.Cryptography;
using San9.Content.Images;
using San9.Content.Packages;
using San9.Importer.San9PkTc101.Images;
using San9.Importer.San9PkTc101.Interface;

namespace San9.Importer.San9PkTc101.Packages;

internal static class OriginalTextures
{
    internal const int ConversionVersion = 70;

    internal static TexturePackage Build(San9ImportSource source, TextureImageSources sourceImages,
        Action<string>? progress, CancellationToken token)
    {
        bool direct = source.Direct;
        string sourceExe = source.Directory.Executable, dataDirectory = source.Directory.Root;
        Dictionary<string, TextureSourceStamp> sources = new(StringComparer.OrdinalIgnoreCase);
        byte[] Read(string path)
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            // Only offline publication needs source fingerprints for incremental rebuilds.
            if (direct) return File.ReadAllBytes(source.Directory.File(name));
            byte[] bytes = source.Read(name);
            if (!sources.ContainsKey(name)) sources.Add(name, new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))));
            return bytes;
        }
        ImageAsset Save(string id, string path, TextureSourceImage image) => sourceImages.Add(id, path, image);
        byte[] exe = direct ? source.Executable : Read(sourceExe);
        var map = MapResourceCompiler.Compile(exe, dataDirectory, Read, Save, progress, token);
        var skin = InterfaceSkinCompiler.Compile(exe, dataDirectory, Read, Save, source.OriginalTextEdits);
        Func<string, string>? locate = direct ? source.Directory.File : null;
        var portraits = PortraitCompiler.Compile(dataDirectory, Read, Save, locate);
        var library = TextureLibraryCompiler.Compile(exe, dataDirectory, Read, Save, progress, token, locate: locate);
        return new TexturePackage(TexturePackage.CurrentSchemaVersion, ConversionVersion, San9PkTc101Detector.SourceBuildId,
            sources.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray(), map, skin, library, portraits);
    }
}
