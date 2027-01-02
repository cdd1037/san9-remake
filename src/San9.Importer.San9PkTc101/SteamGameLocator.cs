using System.Security;
using System.Text;
using Microsoft.Win32;

namespace San9.Importer.San9PkTc101;

/// <summary>Best-effort discovery for the desktop reader. Opening the source still performs the normal checks.</summary>
public static class SteamGameLocator
{
    private const string AppId = "628050";

    public static string? Find()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var (key, value) in new[]
        {
            (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath")
        })
        {
            try
            {
                if (Registry.GetValue(key, value, null) is string root && FindInSteamRoot(root) is { } path)
                    return path;
            }
            catch (Exception error) when (Unavailable(error)) { }
        }
        return null;
    }

    internal static string? FindInSteamRoot(string root)
    {
        if (!LocalPath(root)) return null;
        string index = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        var libraries = Fields(index)
            .Where(pair => pair.Key.Equals("path", StringComparison.OrdinalIgnoreCase) || int.TryParse(pair.Key, out _))
            .Select(pair => pair.Value).Append(root).Where(LocalPath).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string library in libraries)
        {
            try
            {
                string apps = Path.Combine(library, "steamapps");
                string? id = null, folder = null;
                foreach (var (key, value) in Fields(Path.Combine(apps, $"appmanifest_{AppId}.acf")))
                {
                    if (key.Equals("appid", StringComparison.OrdinalIgnoreCase)) id = value;
                    if (key.Equals("installdir", StringComparison.OrdinalIgnoreCase)) folder = value;
                }
                if (id != AppId || string.IsNullOrWhiteSpace(folder) || folder is "." or ".." ||
                    folder.IndexOfAny(['/', '\\', ':']) >= 0) continue;

                string game = Path.GetFullPath(Path.Combine(apps, "common", folder));
                var exe = new FileInfo(Path.Combine(game, "San9WPK.exe"));
                if (exe.Exists && exe.Length == San9PkTc101Detector.SteamSize &&
                    File.Exists(Path.Combine(game, "D_Sce001.S9")) && File.Exists(Path.Combine(game, "M_MsgPK.s9")) &&
                    File.Exists(Path.Combine(game, "G_Common.s9"))) return game;
            }
            catch (Exception error) when (Unavailable(error)) { }
        }
        return null;
    }

    private static bool LocalPath(string path) => Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal);

    private static bool Unavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

    // Steam writes one quoted key/value pair per line. Keep repeated "path" fields from different libraries.
    private static IEnumerable<KeyValuePair<string, string>> Fields(string file)
    {
        string[] lines;
        if (!File.Exists(file)) yield break;
        try { lines = File.ReadAllLines(file, Encoding.UTF8); }
        catch (Exception error) when (Unavailable(error)) { yield break; }
        foreach (string line in lines)
        {
            string[] fields = line.Split('"', 5);
            if (fields.Length == 5 && string.IsNullOrWhiteSpace(fields[0]) && string.IsNullOrWhiteSpace(fields[2]))
                yield return new(fields[1], fields[3].Replace(@"\\", @"\"));
        }
    }
}
