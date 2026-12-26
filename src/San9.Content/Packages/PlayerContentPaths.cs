using San9.Content.Images;

namespace San9.Content.Packages;

/// <summary>Maps logical package paths into one player's editable content library.</summary>
public sealed class PlayerContentPaths
{
    private readonly string _playerRoot;
    internal string Edits { get; }
    public string ContentRoot { get; }
    public string Officers { get; }
    public string Portraits => PackageFiles.Resolve(_playerRoot, PortraitPack.DirectoryName);
    public string Gallery => Path.Combine(_playerRoot, SharedIllustrationPack.DirectoryName);
    public string DisplayNumbers => Path.Combine(_playerRoot, "display-numbers.json");
    public string? SourceMod(string path, string kind, int id) => PackageOverlay.SourceMod(path, kind, id);
    public string ScenarioIndex => Path.Combine(Edits, "player-scenarios.json");

    public PlayerContentPaths(string contentRoot, string playerRoot)
    {
        ContentRoot = Path.GetFullPath(contentRoot);
        _playerRoot = Path.GetFullPath(playerRoot);
        Edits = Path.Combine(_playerRoot, "content-edits");
        Officers = Path.Combine(_playerRoot, "player-officers.json");
        if (Contains(ContentRoot, _playerRoot) || Contains(Edits, ContentRoot))
            throw new ArgumentException("玩家资料目录必须位于转换内容目录之外。", nameof(playerRoot));
    }

    // Keep the file in place so concurrent processes always lock the same object.
    internal FileStream LockEdits()
    {
        Directory.CreateDirectory(_playerRoot);
        try { return new FileStream(Edits + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("无法取得工作区锁，其他进程可能正在保存或发布；请稍后重试。", error); }
    }

    internal bool Owns(string path) => Contains(_playerRoot, path) && !Contains(ContentRoot, path);

    public string PlayerPath(string logicalPath) =>
        PackageFiles.Resolve(Edits, Relative(PlayerDefinitionFiles.PlayerPath(logicalPath)));

    public string ActivePath(string logicalPath)
    {
        string player = PlayerPath(logicalPath);
        return PlayerDefinitionFiles.Exists(player) ? player : OwnedPath(logicalPath);
    }

    public string OwnedPath(string logicalPath)
    {
        string relative = Relative(logicalPath);
        return relative.StartsWith("player-scenarios/", StringComparison.Ordinal)
            ? PackageFiles.Resolve(Edits, relative) : logicalPath;
    }

    private string Relative(string path) => Path.GetRelativePath(ContentRoot, path).Replace('\\', '/');

    private static bool Contains(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..";
    }
}
