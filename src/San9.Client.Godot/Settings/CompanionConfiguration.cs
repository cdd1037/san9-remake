using San9.Core.Domain;

namespace San9.Client.Godot.Settings;

/// <summary>One local companion document; visual preferences never enter simulation settings.</summary>
public sealed record CompanionConfiguration(CompanionSettings Rules, bool FormationAppearanceEnabled)
{
    public bool DisableMapSpeech { get; init; }
    public bool DynamicFlags { get; init; } = true;
    public bool TraditionalFlagLetters { get; init; } = true;
    public bool HighResolutionFlagLetters { get; init; } = true;
    public static CompanionConfiguration Default { get; } = new(CompanionSettings.Default, false);
}
