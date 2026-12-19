using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Content.Interface;

namespace San9.Application.Presentation;

public enum MapReportImportance { Summary, Detailed }

/// <summary>A retained fact, independent of immediate report filtering. Location is where it happened.</summary>
public sealed record MapMessageRecord(string Id, ProducedMessage Message, MapCell? Location = null, int? ForceColorCode = null,
    MapReportImportance Importance = MapReportImportance.Summary)
{
    public string? SoundRole { get; init; }
}

internal static class MapRecordColors
{
    public static int? Resolve(StrategySnapshot before, StrategySnapshot after, int? forceId) =>
        forceId is int id && before.World.Simulation.Controls.Any(c => c.ForceId == id && c.Kind == ControllerKind.Player)
            ? before.Forces.Concat(after.Forces).First(f => f.Id == id).ColorCode : null;
}

/// <summary>Immutable speech inputs captured by its producer before participants or targets disappear.</summary>
public sealed record MapSpeechMessage(string Id, ProducedMessage Message, int SpeakerId, string SpeakerName,
    MapCell Location, CommandMapObject? AnchorObject = null, int? ForceColorCode = null,
    MapSpeechPlacement Placement = MapSpeechPlacement.RightBelow, double DelaySeconds = 0)
{
    public int? UnitId => AnchorObject is { IsUnit: true } unit ? unit.Id : null;

    internal static CommandMapObject? StrategyTarget(DomainEvent fact) => fact switch
    {
        UnitStrategyResolvedEvent unit => new(unit.TargetUnitId, true),
        BurnResolvedEvent burn => new(burn.TargetSettlementId, false),
        SeizeResolvedEvent seize => new(seize.TargetSettlementId, false),
        _ => null
    };
}
