using San9.Application.Presentation;
using San9.Core.Domain;

namespace San9.Client.Godot.Settings;

public enum SelectionViewGroup { Forces, ExplorationRegions, Cities, Facilities, StrategyUnits, MilitaryTargets }
public enum SelectionViewMode { Map, List }

public sealed record SelectionViewPreferences(SelectionViewMode Forces, SelectionViewMode ExplorationRegions,
    SelectionViewMode Cities, SelectionViewMode Facilities, SelectionViewMode StrategyUnits, SelectionViewMode MilitaryTargets)
{
    public static SelectionViewPreferences Default { get; } = new(SelectionViewMode.Map, SelectionViewMode.Map,
        SelectionViewMode.Map, SelectionViewMode.Map, SelectionViewMode.Map, SelectionViewMode.Map);

    public SelectionViewMode Get(SelectionViewGroup group) => group switch
    {
        SelectionViewGroup.Forces => Forces, SelectionViewGroup.ExplorationRegions => ExplorationRegions,
        SelectionViewGroup.Cities => Cities, SelectionViewGroup.Facilities => Facilities,
        SelectionViewGroup.StrategyUnits => StrategyUnits, SelectionViewGroup.MilitaryTargets => MilitaryTargets,
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };

    public SelectionViewPreferences With(SelectionViewGroup group, SelectionViewMode mode) => group switch
    {
        SelectionViewGroup.Forces => this with { Forces = mode },
        SelectionViewGroup.ExplorationRegions => this with { ExplorationRegions = mode },
        SelectionViewGroup.Cities => this with { Cities = mode },
        SelectionViewGroup.Facilities => this with { Facilities = mode },
        SelectionViewGroup.StrategyUnits => this with { StrategyUnits = mode },
        SelectionViewGroup.MilitaryTargets => this with { MilitaryTargets = mode },
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };
}

/// <summary>Client preferences shared across campaigns. No world identity or command draft is persisted.</summary>
public sealed record UiPreferences(int SaveLoadPage, RosterPage RosterPage, EdgeScrollMode EdgeScrollMode,
    bool ShowForces, bool ShowFacilities, bool ShowUnits, bool ShowBoundaries, SelectionViewPreferences SelectionViews)
{
    public WindowPlacement? Window { get; init; }
    public UnitPolicies DeploymentPolicies { get; init; } = new();
    public bool ConstructionAutonomousRetreat { get; init; }
    public bool TransportAutonomousRetreat { get; init; }
    public bool TransportStationOfficers { get; init; }
    public string FontFamily { get; init; } = "";
    // Null selects automatic KaiTi, an empty family selects the embedded font explicitly.
    public string? FlagFontFamily { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public bool AutoAssignOfficerFlag { get; init; } = true;
    public static UiPreferences Default { get; } = new(0, RosterPage.Facilities, EdgeScrollMode.Hover,
        true, true, true, true, SelectionViewPreferences.Default);

    public void Validate()
    {
        Window?.Validate();
        if (FontFamily is null || (FontFamily.Length > 0 && string.IsNullOrWhiteSpace(FontFamily)) ||
            FlagFontFamily is { Length: > 0 } && string.IsNullOrWhiteSpace(FlagFontFamily))
            throw new InvalidDataException("Invalid font family.");
        if (DeploymentPolicies is null || SaveLoadPage < 0 || !Enum.IsDefined(RosterPage) || !Enum.IsDefined(EdgeScrollMode) || SelectionViews is null ||
            Enum.GetValues<SelectionViewGroup>().Any(group => !Enum.IsDefined(SelectionViews.Get(group))))
            throw new InvalidDataException("Invalid UI preferences.");
    }
}

/// <summary>Normal desktop client bounds, retained while maximized, minimized, or fullscreen.</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized)
{
    public void Validate()
    {
        if (Width <= 0 || Height <= 0) throw new InvalidDataException("Invalid window dimensions.");
    }
}
