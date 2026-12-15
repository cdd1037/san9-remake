using San9.Application.Authoring;

namespace San9.Application.Tests;

public sealed partial class SharedDataEditorWorkspaceTests
{
    [Fact]
    public async Task HistoryRestoresMilitaryLinksAndCatalogBaselinesAndReservesAbandonedIdentities()
    {
        await CreateSharedNavalRules();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var history = editor.History;
        var copy = await editor.CreateFormationAsync(7001);
        var original = editor.Definitions;
        await editor.DeleteFormationAsync(copy.Id, removeCompatibility: true);
        Assert.True(history.Undo());
        Assert.Same(original, editor.Definitions);
        Assert.Contains(copy.Id, editor.GetTactic(6000).CompatibleFormations);
        Assert.True(history.Redo());
        Assert.DoesNotContain(copy.Id, editor.GetTactic(6000).CompatibleFormations);
        Assert.True(history.Undo());
        editor.SetFormation(copy with { MovementBudget = 44 });
        editor.RestoreFormation(copy.Id);
        Assert.Equal(copy.MovementBudget, editor.GetFormation(copy.Id).MovementBudget);
        while (history.Undo()) { }
        Assert.False(editor.HasChanges);
        Assert.True((await editor.CreateFormationAsync(7001)).Id > copy.Id);
        Assert.False(history.Redo());
        await editor.CheckAsync();
        Assert.False(File.Exists(editor.PlayerDefinitionPath));
        Assert.True(history.CanUndo);
        await editor.SaveAsync();
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public async Task HistoryTracksPeopleAndRuleEditsIndependentlyAcrossSaveFailures()
    {
        await CreateSharedMilitary();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var person = await editor.CreateOfficerAsync();
        editor.SetOfficer(person with { Name = "改名" });
        await editor.DeleteOfficerAsync(person.Id);
        Assert.True(editor.History.Undo());
        Assert.Equal("改名", editor.GetOfficer(person.Id).Name);
        editor.RestoreOfficer(person.Id);
        Assert.Equal(person, editor.GetOfficer(person.Id));
        editor.SetFormationCatalog(editor.GetFormationCatalog(7000) with { Name = "" });
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveAsync());
        Assert.True(editor.History.Undo());
        Assert.True(editor.IsOfficerChanged(person.Id));
        await editor.SaveAsync();
        Assert.False(editor.HasChanges);
        Assert.Equal(person.Name, (await SharedDataEditorWorkspace.OpenAsync(Player)).GetOfficer(person.Id).Name);
    }
}

public sealed partial class TreasureDataEditorWorkspaceTests
{
    [Fact]
    public async Task ImageImportAndItsReferenceUndoTogetherWithoutWritingAnything()
    {
        await Create();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player, treasureIllustrationRoot: Path.Combine(UserRoot, "images"));
        var before = editor.GetTreasure(901);
        editor.ImportTreasureImage(901, "新图", IllustrationPixels());
        var key = editor.GetTreasure(901).ImageKey!;
        Assert.True(editor.History.Undo());
        Assert.Equal(before, editor.GetTreasure(901));
        Assert.False(editor.HasChanges);
        Assert.True(editor.History.Redo());
        Assert.Equal(key, editor.GetTreasure(901).ImageKey);
        Assert.Equal(IllustrationPixels().Width, editor.Illustrations!.ReadImage(key).Width);
        Assert.False(File.Exists(editor.Illustrations.ManifestPath));
    }
}

public sealed partial class ScenarioEditorWorkspaceTests
{
    [Fact]
    public async Task ScenarioHistoryCoalescesTypingAndRestoresPreviewAndWorldInOneStep()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var before = editor.Document;
        editor.History.TypingTarget = 1;
        editor.SetDescription("新", "简介");
        editor.SetDescription("新剧本", "简介");
        editor.History.TypingTarget = 0;
        editor.Update(before with { Year = 212 });
        editor.RestoreOpened();
        Assert.False(editor.HasChanges);
        Assert.True(editor.History.Undo());
        Assert.Equal("新剧本", editor.Preview.Title);
        Assert.Equal(212, editor.Document.Year);
        Assert.True(editor.History.Undo());
        Assert.Same(before, editor.Document);
        Assert.True(editor.History.Undo());
        Assert.False(editor.HasChanges);
        Assert.False(editor.History.CanUndo);
        Assert.True(editor.History.Redo());
        await editor.SaveAsync();
        Assert.False(editor.History.CanRedo);
        Assert.False(editor.History.CanUndo);
    }
}
