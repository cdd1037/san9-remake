using San9.Content.Images;

namespace San9.Content.Interface;

public sealed record InterfaceSkin(int SchemaVersion, ImageAsset[] Assets, Dictionary<string,string> Roles, Dictionary<string,string> Colors,
    Dictionary<string, CursorDefinition> Cursors)
{
    public const int CurrentSchemaVersion = 65;

    public FlagPattern? Flags { get; init; }

    public string ForceRgb(int code) => Core.Domain.ForceColors.IsRgb(code)
        ? Core.Domain.ForceColors.Rgb(code).ToString("X6") : Colors[$"overview-force-{code}"];
    [System.Text.Json.Serialization.JsonRequired]
    public Dictionary<int, TargetMarkerOffset> BuildingTargetOffsets { get; init; } = [];
    [System.Text.Json.Serialization.JsonRequired]
    public Dictionary<int, TargetMarkerOffset> BuildingArrowOffsets { get; init; } = [];
    private static readonly string[] BaseUiAssets = ["narration-portrait-frame", "narration-middle", "narration-right", "narration-affiliation",
        "narration-portrait-next-0", "narration-portrait-next-1", "narration-portrait-next-2", "narration-portrait-next-3", "narration-portrait-next-4", "narration-portrait-next-5",
        "narration-result-next-0", "narration-result-next-1", "narration-result-next-2", "narration-result-next-3", "narration-result-next-4", "narration-result-next-5", "narration-result-next-6",
        "information-menu-button-left", "information-menu-button-middle", "information-menu-button-right", "top-frame", "radar-frame", "sidebar-frame", "roster-scroll-decoration",
        "scroll-track-top", "scroll-track-middle", "scroll-track-bottom",
        "scroll-thumb-top", "scroll-thumb-middle", "scroll-thumb-bottom", "button-scroll-up", "button-scroll-down",
        "field-left", "field-middle", "field-right", "ruler-frame", "region-frame",
        "message-left", "message-middle", "message-right", "button-pause", "turn-progress-frame", "turn-progress-fill",
        "turn-record-panel", "turn-command-panel", "turn-command-remaining-frame", "turn-command-remaining-fill",
        "roster-row-left", "roster-row-middle", "roster-row-right",
        "bar-morale-frame", "bar-morale-normal", "bar-morale-warning", "bar-morale-critical",
        "bar-durability-frame", "bar-durability-normal", "bar-durability-warning", "bar-durability-critical",
        "icon-merchant", "icon-training", "icon-construction", "icon-transport", "icon-emperor", "icon-commanded",
        "season-spring", "season-summer", "season-autumn", "season-winter",
        "season-cover-0", "season-cover-1", "season-cover-2", "season-cover-3",
        "button-territory", "button-facilities", "button-officers", "button-units",
        "button-information", "button-functions", "button-help", "button-map-mode", "button-advance",
        "overview-background", "overview-terrain", "overview-ranking",
        "button-overview-forces", "button-overview-facilities", "button-overview-units"];
    public static IReadOnlyList<string> RequiredUiAssets { get; } = Array.AsReadOnly(BaseUiAssets.SelectMany(id =>
        (id.StartsWith("button-", StringComparison.Ordinal) || id.StartsWith("roster-row-", StringComparison.Ordinal) || id.StartsWith("information-menu-button-", StringComparison.Ordinal))
            ? Enumerable.Range(0, id == "button-territory" ? 6 : 4).Select(frame => frame == 0 ? id : $"{id}-{frame}")
            : [id])
        .Concat(new[] { "top-left", "top", "top-right", "left", "center", "right", "bottom-left", "bottom", "bottom-right" }.Select(p => "information-menu-" + p))
        .Concat(new[] { "advance", "submenu" }.SelectMany(kind => new[] { "left", "middle", "right" }
            .SelectMany(part => Enumerable.Range(0, 4).Select(frame => $"shortcut-{kind}-{part}" + (frame == 0 ? "" : $"-{frame}")))))
        .Concat(new[] { "shortcut-separator" })
        .Concat(new[] { "top-left", "top", "top-right", "left", "center", "right", "bottom-left", "bottom", "bottom-right" }.Select(p => "map-object-picker-" + p))
        .Concat(new[] { "left", "middle", "right" }.SelectMany(p => Enumerable.Range(0, 4)
            .Select(frame => "map-object-row-" + p + (frame == 0 ? "" : $"-{frame}"))))
        .Concat(new[] { "top-left", "top", "top-right", "left", "right", "bottom-left", "bottom", "bottom-right", "ornament" }.Select(p => "information-frame-" + p))
        .Concat(new[] { "left", "middle", "right" }.SelectMany(p => new[] { "information-title-" + p, "information-footer-" + p }))
        .Concat(Enumerable.Range(0, 4).Select(f => "information-map-city" + (f == 0 ? "" : $"-{f}")))
        .Concat(Enumerable.Range(0, 4).Select(f => "detail-chronicle-input" + (f == 0 ? "" : $"-{f}")))
        .Concat(new[] { "information-summary", "information-map-selected", "progress-record-side" })
        .Concat(new[] { "top-left", "top", "top-right", "left", "center", "right", "bottom-left", "bottom", "bottom-right" }.Select(p => "progress-record-" + p))
        .Concat(new[] { "left", "middle", "right", "close", "map-left", "map-middle", "map-right" }.SelectMany(p => Enumerable.Range(0, 4).Select(f => "information-action-" + p + (f == 0 ? "" : $"-{f}"))))
        .Concat(new[] { "catalog-checkbox", "catalog-accept-left", "catalog-accept-middle", "catalog-accept-right", "catalog-bulk-left", "catalog-bulk-middle", "catalog-bulk-right", "catalog-header-left", "catalog-header-middle", "catalog-header-right", "catalog-row-left", "catalog-row-middle", "catalog-row-right", "catalog-help", "catalog-scroll-up", "catalog-scroll-down" }
            .SelectMany(p => Enumerable.Range(0,4).Select(f => p + (f == 0 ? "" : $"-{f}"))))
        .Concat(Enumerable.Range(0,6).Select(f => "catalog-tab" + (f == 0 ? "" : $"-{f}")))
        .Concat(new[] { "top-left", "top", "top-right", "bottom-left", "bottom", "bottom-right" }.Select(p => "catalog-frame-" + p))
        .Concat(new[] { "catalog-sort-up", "catalog-sort-down", "catalog-portrait-frame" })
        .Concat(new[] { "track", "thumb" }.SelectMany(p => new[] { "top", "middle", "bottom" }.Select(s => "catalog-scroll-" + p + "-" + s)))
        .Concat(new[] { "top-left", "top", "top-right", "left", "right", "bottom-left", "bottom", "bottom-right" }.Select(p => "catalog-tabs-" + p))
        .Concat(new[] { "own", "other", "friendly" }.SelectMany(t =>
            new[] { "city", "facility", "unit" }.Select(p => $"hover-{t}-{p}")))
        .Concat(TargetSelectionSkin.RequiredRoles).Concat(CommandMenuSkin.RequiredRoles).Concat(DeploymentSkin.RequiredRoles).Append("hover-divider").Concat(OfficerDetailSkin.RequiredRoles).Append("information-background")
        .Concat(new[] { "strategy", "execution" }.SelectMany(p => Enumerable.Range(0, 4).Select(f => $"turn-title-{p}-{f}")))
        .Concat(new[] { "yes", "no" }.SelectMany(p => Enumerable.Range(0, 4).Select(f => $"dialog-{p}-{f}")))
        .Append("dialog-frame").Concat(SaveLoadSkin.RequiredRoles).Concat(MapSpeechSkin.RequiredRoles).Concat(WorldEditorSkin.RequiredRoles)
        .Concat(new[] { "left", "middle", "right" }.Select(p => "environment-label-" + p))
        .Concat(new[] { "left", "middle", "right" }.SelectMany(p => Enumerable.Range(0, 4).Select(f => "environment-choice-" + p + (f == 0 ? "" : "-" + f))))
        .Concat(new[] { "top-left", "top", "top-right", "left", "right", "bottom-left", "bottom", "bottom-right" }.Select(p => "narration-image-frame-" + p))
        .Concat(new[]{"left","middle","right"}.SelectMany(p=>Enumerable.Range(0,4).Select(f=>"decision-choice-"+p+(f==0 ? "" : "-"+f))))
        .Concat(Enumerable.Range(0, 5).Select(f => "minimap-command-pulse" + (f == 0 ? "" : $"-{f}")))
        .Concat(Enumerable.Range(0, 5).Select(f => "minimap-record-pulse" + (f == 0 ? "" : $"-{f}")))
        .Concat(new[] { "arrow-up-right", "arrow-down-right", "crossed-arrows", "empty-square", "question", "turn-arrow", "book", "waves", "circle" }
            .SelectMany(id => new[] { $"text-icon-{id}-16", $"text-icon-{id}-24" })).Append("text-icon-city-16").ToArray());

    public void Validate()
    {
        Flags?.Validate();
        if (SchemaVersion != CurrentSchemaVersion || Assets.Select(a => a.Id).Distinct().Count() != Assets.Length)
            throw new InvalidDataException("Invalid interface skin version or duplicate assets.");
        if (BuildingTargetOffsets is null || BuildingTargetOffsets.Any(p => p.Key < 0 || p.Value is null) ||
            BuildingArrowOffsets is null || BuildingArrowOffsets.Any(p => p.Key < 0 || p.Value is null))
            throw new InvalidDataException("Invalid building target offsets.");
        ImageAssetFiles.ValidateCatalog(Assets);
        var assets = Assets.ToDictionary(a => a.Id);
        if (Cursors is null || CursorDefinition.EdgeScrollRoles.Any(role => !Cursors.ContainsKey(role)) ||
            Cursors.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is null ||
                !assets.TryGetValue(p.Value.Asset, out var image) || image.Width > 128 || image.Height > 128 ||
                p.Value.HotspotX < 0 || p.Value.HotspotX >= image.Width ||
                p.Value.HotspotY < 0 || p.Value.HotspotY >= image.Height))
            throw new InvalidDataException("Invalid interface cursors or hotspots.");
        if (Enumerable.Range(0, 51).Any(i => !Colors.ContainsKey($"overview-force-{i}")) ||
            !Colors.ContainsKey("roster-available") || !Colors.ContainsKey("roster-unavailable") ||
            new[] { "map-record-normal", "map-record-hover", "map-record-pressed", "map-speech-text", "map-speech-name-shadow" }.Any(role => !Colors.ContainsKey(role)) ||
            Colors.Values.Any(c => c.Length != 6 || !uint.TryParse(c, System.Globalization.NumberStyles.HexNumber, null, out _)))
            throw new InvalidDataException("Missing or invalid interface colors.");
        if (RequiredUiAssets.Any(id => !Roles.TryGetValue(id, out var asset) || !assets.ContainsKey(asset)) ||
            Roles.Values.Any(id => !assets.ContainsKey(id)) ||
            Assets.Any(a => a.Width <= 0 || a.Height <= 0))
            throw new InvalidDataException("Invalid interface skin assets.");
    }
}
