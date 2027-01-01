using System.Collections.Frozen;
using System.Collections.Immutable;
using San9.Content.Interface;
using San9.Content.Maps;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Rendering;

namespace San9.Application.Presentation;

public enum BattleMessageChannel { MapSpeech, Dialogue, DuelDialogue }
public sealed record BattleMapBatch(double Time, int FirstFactIndex, int LastFactIndex, string? AfterDialogueId);
public sealed record BattlePreludeCue(string Id, double Start, double End, BattleObjectContext Target)
{
    public int FactIndex { get; init; }
    public string? AfterDialogueId { get; init; }
}
public sealed record BattleMessageCue(string Id, double Time, CommandMessage Message,
    BattleMessageChannel Channel = BattleMessageChannel.MapSpeech)
{
    public string? SceneId { get; init; }
    public int FactIndex { get; init; }
    public string? AfterDialogueId { get; init; }
}
public sealed record BattleRecordCue(double Time, MapMessageRecord Record, string? SoundRole = null)
{
    public int FactIndex { get; init; }
    public string? AfterDialogueId { get; init; }
}
public readonly record struct BattlePanelLabels(string? Force, string? Settlement, string? Commander);

public sealed record BattleVisualCue(string Id, double Start, double End, BattleObjectContext Source,
    BattleObjectContext Target, int TacticId, int ActorId, bool Blocked, bool Doubled,
    uint SoldierLoss, int DurabilityLoss, int MoraleLoss, BattleSprite? Effect, BattleZoomDefinition? Zoom)
{
    public BattlePanelLabels SourceLabels { get; init; }
    public BattlePanelLabels TargetLabels { get; init; }
    public bool IsMapEffect => Zoom is null && !ScreenEffect;
    public uint SoldierGain { get; init; }
    public bool ScreenEffect { get; init; }
    public string? PreludeId { get; init; }
    public double? FadeOutStart { get; init; }
    public double? EntranceStart { get; init; }
    public int MoraleGain { get; init; }
    public int FactIndex { get; init; }
    public string? AfterDialogueId { get; init; }
    public BattleZoomPlayback? Playback { get; init; }
    public BattleOfficerPlayback? Officers { get; init; }
    public ImmutableArray<BattleSceneLayer> Backdrop { get; init; } = [];
}
public sealed record BattleValueCue(double Time, int TargetId, bool IsSettlement, long Soldiers, int Morale, int Durability, UnitCondition? Condition = null)
{
    public int FactIndex { get; init; }
    public string? AfterDialogueId { get; init; }
}
public sealed record BattleMapChangeCue(double Time, int FactIndex, int? RemovedUnitId, SettlementView? Settlement,
    string? AfterDialogueId = null)
{
    // A brief display correction, independent of daily marching time and movement cost.
    public const double DisplacementDuration = .1;
    public UnitDisplacedEvent? Displacement { get; init; }
    public UnitTerminatedEvent? Retirement { get; init; }
    public FacilityConstructionChangedEvent? Construction { get; init; }
    public double End => Time + (Displacement is null ? 0 : DisplacementDuration);
    public (double X, double Y, int Direction) SampleDisplacement(double time)
    {
        var move = Displacement ?? throw new InvalidOperationException("No unit displacement in this cue.");
        double t = Math.Clamp((time - Time) / (End - Time), 0, 1);
        return (move.From.X + ((double)move.To.X - move.From.X) * t,
            move.From.Y + ((double)move.To.Y - move.From.Y) * t, UnitVisuals.Direction(move.From, move.To));
    }
}
public sealed record BattleMapEffectCue(string Id, double Start, BattleObjectContext Target, BattleSprite Sprite)
{
    public bool BeforeDialogues { get; init; }
    public int FactIndex { get; init; }
    public string? AfterDialogueId { get; init; }
}
public sealed record BattleMapNumberCue(string Id, double Start, BattleObjectContext Target, long Amount)
{
    public int FactIndex { get; init; }
    public string? AfterDialogueId { get; init; }
}

/// <summary>Occurrence ordered, immutable presentation. Text choices and identities are fixed before playback.</summary>
public sealed class BattlePresentationPlan
{
    public IReadOnlyList<BattlePreludeCue> Preludes { get; }
    public IReadOnlyList<BattleMapBatch> MapBatches { get; }
    public IReadOnlyList<DuelSceneCue> Duels { get; }
    public IReadOnlyList<BattleMessageCue> Messages { get; }
    public IReadOnlyList<BattleRecordCue> Records { get; }
    public IReadOnlyList<BattleVisualCue> Visuals { get; }
    public IReadOnlySet<string> PresentedFeedback { get; }
    public double Duration { get; }
    public IReadOnlyList<BattleValueCue> Values { get; }
    public IReadOnlyList<BattleMapChangeCue> MapChanges { get; }
    public IReadOnlyList<BattleMapEffectCue> MapEffects { get; }
    public IReadOnlyList<BattleMapNumberCue> MapNumbers { get; }
    public BattleMapNumberDefinition? NumberDefinition { get; }
    internal BattlePresentationPlan(List<BattleMessageCue> messages, List<BattleRecordCue> records, List<BattleVisualCue> visuals, List<BattleValueCue> values,
        List<BattleMapEffectCue> effects, List<BattleMapNumberCue> numbers, BattleMapNumberDefinition? numberDefinition, HashSet<string> feedback, double duration, List<DuelSceneCue> duels,
        List<BattleMapChangeCue> mapChanges, List<BattleMapBatch> batches, List<BattlePreludeCue> preludes)
    {
        Preludes = preludes.AsReadOnly();
        MapBatches = batches.AsReadOnly();
        Duels = duels.AsReadOnly();
        Messages = messages.AsReadOnly(); Records = records.AsReadOnly(); Visuals = visuals.AsReadOnly(); Values = values.AsReadOnly();
        MapEffects = effects.AsReadOnly(); MapNumbers = numbers.AsReadOnly(); NumberDefinition = numberDefinition;
        MapChanges = mapChanges.AsReadOnly();
        PresentedFeedback = feedback.ToFrozenSet(); Duration = duration;
    }

    public static BattlePresentationPlan Create(StrategySnapshot before, StrategySnapshot after,
        IReadOnlyList<DomainEvent> events, WorldMessageContext context, TextCatalog texts, CommandPresentation content,
        IReadOnlyDictionary<int, int>? buildingTypes = null, MapPackage? map = null, bool tacticScenesEnabled = true, bool duelScenesEnabled = true,
        MessageSceneMode scenes = MessageSceneMode.Standard) =>
        new BattlePresentationBuilder(before, after, events, context, texts, content, buildingTypes, map,
            tacticScenesEnabled && scenes != MessageSceneMode.Silent, duelScenesEnabled && scenes != MessageSceneMode.Silent, scenes).Build();
}
