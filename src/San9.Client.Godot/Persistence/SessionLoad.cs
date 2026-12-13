using San9.Application;
using San9.Application.Persistence;
using San9.Content.Scenarios;

namespace San9.Client.Godot.Persistence;

/// <summary>Keep the original save and its scenario identity until the target content is ready.</summary>
public sealed record SessionLoad(string ScenarioId, SaveEnvelope Save)
{
    public static SessionLoad FromSlot(SlotSaveDocument document) => new(document.Header.Summary.ScenarioId, document.Save);

    public static SessionLoad ReadQuick(string path, string currentScenario)
    {
        var save = SaveService.ReadEnvelope(path);
        // Older quick saves have no slot header and predate the scenario ID field.
        return new(save.Session.ScenarioId ?? currentScenario, save);
    }

    public bool CanReuse(ScenarioInitialState current, SessionDefinitions definitions)
    {
        // Extra officers alter the text and portrait bindings prepared with the scene.
        var required = Save.Session.Definitions;
        return ScenarioId == current.ScenarioId && Save.Session.ContentSetId == current.ContentSetId &&
            required.OfficerIds.SequenceEqual(definitions.OfficerIds) && required.Forces.SequenceEqual(definitions.Forces);
    }

    public GameSession Restore(ScenarioInitialState definition)
    {
        if (ScenarioId != definition.ScenarioId)
            throw new SaveException(SaveFailure.InvalidState, "Save requires a different scenario.");
        return SaveService.Load(Save, definition);
    }
}
