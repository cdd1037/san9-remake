namespace San9.Importer.San9PkTc101;

/// <summary>All original inputs belong to one selected game installation directory.</summary>
public sealed class San9SourceDirectory
{
    public string Root { get; }
    public string Executable { get; }

    public San9SourceDirectory(string directory)
    {
        Root = Path.GetFullPath(directory);
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException($"Game directory not found: {Root}");
        // Preserve the existing selection when both builds are installed together.
        Executable = new[] { "San9PK.exe", "San9WPK.exe" }
            .Select(name => Path.Combine(Root, name)).FirstOrDefault(System.IO.File.Exists)
            ?? throw new FileNotFoundException("原版目录中未找到 San9PK.exe 或 San9WPK.exe。");
    }

    public string File(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            Path.IsPathRooted(name) || name.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new ArgumentException("Source file must be a file name inside the selected game directory.", nameof(name));
        string path = Path.Combine(Root, name);
        if (System.IO.File.Exists(path)) return path;
        // Steam archives mix .s9 and .S9. Match only a literal filename on case-sensitive volumes.
        return System.IO.Directory.EnumerateFiles(Root)
            .SingleOrDefault(file => string.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"Missing game file: {name}", path);
    }
}
