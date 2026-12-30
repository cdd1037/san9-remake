using San9.Content.Mods;
using San9.Content.Packages;
using San9.Mod.Hosting;

namespace San9.Client.Godot.Persistence;

/// <summary>Client-owned storage paths, selected once at startup independently of the working directory.</summary>
public sealed class ClientDataPaths
{
    public ModLibrary Library { get; }
    public string Root => Library.Root;
    public string Settings => Path.Combine(Library.SharedRoot, "user-settings.json");
    public string UiPreferences => Path.Combine(Library.SharedRoot, "ui-preferences.json");
    public string Notices => Path.Combine(Library.SharedRoot, "notices");
    public string CompanionSettings => Path.Combine(Library.SharedRoot, "companion-settings.json");
    public string Profile => Path.Combine(Library.SharedRoot, "profile.json");
    public ModRuntime? Mods { get; init; }
    public string Workspace => Mods?.Workspace ?? Library.Workspace(ModProfiles.DefaultId);
    public PlayerContentPaths ForContent(string contentRoot) => new(contentRoot, Workspace);
    internal string SaveRoot => Path.Combine(Workspace, "saves");
    public string QuickSave => Path.Combine(SaveRoot, "quick.save.json");
    public string SaveSlots => Path.Combine(SaveRoot, "slots");

    public ClientDataPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("An absolute filesystem path is required.", nameof(root));
        Library = new(root);
    }
}
