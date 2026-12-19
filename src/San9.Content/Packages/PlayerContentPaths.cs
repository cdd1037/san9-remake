namespace San9.Content.Packages;

/// <summary>Maps logical package paths into one player's editable content library.</summary>
public sealed class PlayerContentPaths
{
    private readonly IReadOnlyDictionary<string, string>? _staged;
    private readonly string _playerRoot;
    private readonly string _edits;
    public string ContentRoot { get; }
    public string Officers { get; }
    public string DisplayNumbers => Path.Combine(_playerRoot, "display-numbers.json");
    public string? SourceMod(string path, string kind, int id) => PackageOverlay.SourceMod(path, kind, id);
    public string ScenarioIndex => Path.Combine(_edits, "player-scenarios.json");

    public PlayerContentPaths(string contentRoot, string playerRoot)
    {
        ContentRoot = Path.GetFullPath(contentRoot);
        _playerRoot = Path.GetFullPath(playerRoot);
        _edits = Path.Combine(_playerRoot, "content-edits");
        Officers = Path.Combine(_playerRoot, "player-officers.json");
        if (Contains(ContentRoot, _playerRoot) || Contains(_edits, ContentRoot))
            throw new ArgumentException("玩家资料目录必须位于转换内容目录之外。", nameof(playerRoot));
    }

    private PlayerContentPaths(PlayerContentPaths source, IReadOnlyDictionary<string, string> staged)
    {
        ContentRoot = source.ContentRoot;
        Officers = source.Officers;
        _playerRoot = source._playerRoot;
        _edits = source._edits;
        _staged = staged;
    }

    internal PlayerContentPaths WithStaged(IReadOnlyDictionary<string, string> staged) => new(this, staged);
    internal string ReadPath(string path) => _staged?.GetValueOrDefault(path) ?? path;
    internal string OfficersReadPath => ReadPath(Officers);
    internal bool Owns(string path) => Contains(_playerRoot, path) && !Contains(ContentRoot, path);

    public string PlayerPath(string logicalPath) =>
        PackageFiles.Resolve(_edits, Relative(PlayerDefinitionFiles.PlayerPath(logicalPath)));

    public string BasePath(string logicalPath) => ReadPath(OwnedPath(logicalPath));
    internal string OverlayReadPath(string logicalPath) => ReadPath(PlayerPath(logicalPath));

    public string ActivePath(string logicalPath)
    {
        string player = OverlayReadPath(logicalPath);
        return PlayerDefinitionFiles.Exists(player) ? player : BasePath(logicalPath);
    }

    public string OwnedPath(string logicalPath)
    {
        string relative = Relative(logicalPath);
        return relative.StartsWith("player-scenarios/", StringComparison.Ordinal)
            ? PackageFiles.Resolve(_edits, relative) : logicalPath;
    }

    private string Relative(string path) => Path.GetRelativePath(ContentRoot, path).Replace('\\', '/');

    private static bool Contains(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..";
    }
}
