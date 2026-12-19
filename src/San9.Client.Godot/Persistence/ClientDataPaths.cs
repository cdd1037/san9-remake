using San9.Content.Images;
using San9.Content.Packages;
using San9.Mod.Hosting;

namespace San9.Client.Godot.Persistence;

/// <summary>Client-owned storage paths, selected once at startup independently of the working directory.</summary>
public sealed class ClientDataPaths
{
    public string Root { get; }
    public string Settings => Path.Combine(Root, "user-settings.json");
    public string UiPreferences => Path.Combine(Root, "ui-preferences.json");
    public string CompanionSettings => Path.Combine(Root, "companion-settings.json");
    public string Profile => Path.Combine(Root, "profile.json");
    public ModRuntime? Mods { get; init; }
    public string Workspace => Mods?.Workspace ?? Root;
    private string SaveRoot => Mods?.Plan.Profile is null or "default" ? Root : Workspace;
    public string PortraitPack => Path.Combine(Workspace, "portrait-packs", "my-portraits");
    public string SharedIllustrations => SharedIllustrationPackFiles.WorkspaceRoot(Workspace);
    public PlayerContentPaths ForContent(string contentRoot) => new(contentRoot, Workspace);
    public string QuickSave => Path.Combine(SaveRoot, "saves", "quick.save.json");
    public string SaveSlots => Path.Combine(SaveRoot, "saves", "slots");

    public ClientDataPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("An absolute filesystem path is required.", nameof(root));
        Root = Path.GetFullPath(root);
    }
}
