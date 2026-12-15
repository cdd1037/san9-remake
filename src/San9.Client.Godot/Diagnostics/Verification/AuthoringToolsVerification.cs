using Godot;
using San9.Application.Authoring;
using San9.Client.Godot.Diagnostics;
using San9.Client.Godot.Persistence;
using San9.Content.Packages;
using San9.Core.Domain;
using static San9.Client.Godot.Diagnostics.VerificationSupport;

namespace San9.Client.Godot;

/// <summary>Exercise the actual client controls with an isolated, unpublished workspace.</summary>
public partial class AuthoringToolsVerification : Node
{
    private string _root = "", _output = "";
    private ClientDataPaths _paths = null!;
    private TextureService _textures = null!;

    public override void _Ready() => Callable.From(() => { _ = Run(); }).CallDeferred();

    private static T Find<T>(Node owner, string name) where T : Node =>
        owner.FindChild(name, true, false) as T ?? throw new InvalidOperationException($"Missing {typeof(T).Name} {name}");

    private static void Press(Node owner, string name)
    {
        var button = Find<Button>(owner, name);
        Check(!button.Disabled && button.IsVisibleInTree(), $"Button unavailable: {name}");
        button.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private static void Type(Node owner, string name, string text)
    {
        var field = Find<LineEdit>(owner, name);
        field.Text = text;
        field.EmitSignal(LineEdit.SignalName.TextChanged, text);
    }

    private static void Shortcut(Node owner, Key key, bool shift = false)
    {
        owner.GetViewport().GuiReleaseFocus();
        foreach (bool pressed in new[] { true, false })
            owner.GetViewport().PushInput(new InputEventKey { Keycode = key, CtrlPressed = true, ShiftPressed = shift, Pressed = pressed });
    }

    private async Task Until(Func<bool> predicate, Func<string> status)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!predicate())
        {
            string text = status();
            if (text.Contains("失败") || text.Contains("未完成") || timer.Elapsed.TotalSeconds > 55)
                throw new InvalidOperationException("Editor did not become ready. " + text);
            await Frames(this);
        }
        await Frames(this, 2);
    }

    private async Task Picture(string name)
    {
        await Frames(this, 3);
        foreach (var dialog in FindChildren("*", "ConfirmationDialog", true, false).OfType<ConfirmationDialog>().Where(d => d.Visible))
        {
            var size = GetViewport().GetVisibleRect().Size;
            Check(dialog.Position.Y >= 0 && dialog.Position.Y + dialog.Size.Y <= size.Y &&
                dialog.Position.X >= 0 && dialog.Position.X + dialog.Size.X <= size.X,
                $"{name} extends beyond viewport {size} at {dialog.Position} with size {dialog.Size}.");
        }
        if (DisplayServer.GetName() != "headless" && OS.GetCmdlineUserArgs().Contains("--captures"))
            await VerificationSupport.Capture(this, Path.Combine(_output, name + ".png"), _textures);
        GD.Print("AUTHORING_VIEW " + name);
    }

    private async Task Run()
    {
        try
        {
            var generated = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "..", "local", "generated"));
            _root = Path.Combine(generated, "content");
            _output = Path.Combine(generated, "verification", "authoring-tools");
            _paths = new(Path.Combine(_output, "draft-" + Guid.NewGuid().ToString("N")));
            var catalog = await ContentCatalogFiles.LoadAsync(_root);
            var textureRoot = PackageFiles.Resolve(_root, catalog.Textures);
            var package = await TexturePackageFiles.LoadAsync(textureRoot);
            _textures = new TextureService();
            _textures.Initialize(package, textureRoot);
            AddChild(_textures);
            await Shared();
            await Scenario();
            await Portrait();
            await Map();
            GD.Print("AUTHORING_TOOLS_OK");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr(error); GetTree().Quit(1); }
    }

    private async Task Shared()
    {
        var editor = new SharedDataEditor { ContentRoot = _root, DataPaths = _paths, Service = _textures, Closed = () => { } };
        AddChild(editor);
        string Status() => Find<Label>(editor, "SharedDataStatus").Text;
        await Until(() => !Find<Button>(editor, "SaveSharedData").Disabled, Status);
        await Picture("basic-rules");
        var tabs = Find<TabContainer>(editor, "SharedDataPages");
        var page = tabs.GetChildren().OfType<FormationEditorPage>().Single();
        var workspace = page.Workspace;
        var ships = workspace.Formations.Where(f => f.TravelMode == TravelMode.Water && workspace.HasEditableTechnology(f.Id)).ToArray();
        var original = ships.FirstOrDefault(f => workspace.FormationNames[f.Id] == "楼船") ?? ships.First();
        var before = workspace.Formations.Length;
        Shortcut(editor, Key.P);
        await Frames(this);
        var navigator = Find<ConfirmationDialog>(editor, "EditorNavigator");
        Type(navigator, "EditorQuery", $"阵形 {original.Id}");
        await Picture("directory");
        navigator.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Frames(this, 3);
        Check(page.SelectedId == original.Id && tabs.CurrentTab == page.GetIndex(), "Directory selected a different ship.");
        await Picture("formation");
        Shortcut(editor, Key.F);
        Check(Find<LineEdit>(page, "FormationSearch").HasFocus(), "Ctrl+F did not focus local search.");
        Type(page, "FormationSearch", "missing-entry");
        Check(page.SelectedId is null && !Find<LineEdit>(page, "FormationName").Editable &&
            Find<Button>(page, "CopyFormation").Disabled, "An invisible formation was still editable.");
        Type(page, "FormationSearch", $"#{original.Id} {workspace.FormationNames[original.Id]}");
        Check(page.SelectedId == original.Id, "Combined search failed.");
        var sections = Find<TabContainer>(page, "FormationPages");
        sections.CurrentTab = sections.GetNode<Control>("完整数据").GetIndex();
        var raw = Find<TextEdit>(page, "FormationJson");
        await Picture("formation-json");
        Check(raw.Size.Y >= 280 && raw.GetGlobalRect().End.Y <= GetViewport().GetVisibleRect().End.Y,
            "Formation JSON editor is clipped.");
        string valid = raw.Text;
        raw.Text = "{";
        raw.EmitSignal(TextEdit.SignalName.TextChanged);
        Type(page, "FormationSearch", "missing-entry");
        Check(page.SelectedId == original.Id && raw.Text == "{" && page.HasPendingChanges, "Filtering lost invalid raw input.");
        raw.Text = valid;
        raw.EmitSignal(TextEdit.SignalName.TextChanged);
        sections.CurrentTab = 0;
        Check(!workspace.HasChanges, "Reapplying unchanged JSON created a difference.");
        Press(page, "CopyFormationWithTechnology");
        await Until(() => page.CanProcess() && page.SelectedId != original.Id, Status);
        var copy = workspace.GetFormation(page.SelectedId!.Value);
        Check(copy.RequiredTacticId != original.RequiredTacticId, "Independent technology not created.");
        Press(page, "FormationRequiredTactic");
        var picker = Find<LineEdit>(page, "FormationRequiredTacticSearch");
        Type(page, "FormationRequiredTacticSearch", "missing-entry");
        var choices = Find<ItemList>(page, "FormationRequiredTacticCandidates");
        Check(choices.ItemCount == 0 && ((ConfirmationDialog)picker.GetWindow()).GetOkButton().Disabled,
            "An empty search could clear the requirement.");
        Type(page, "FormationRequiredTacticSearch", $"#{original.RequiredTacticId}");
        await Picture("choose-technology");
        picker.EmitSignal(LineEdit.SignalName.TextSubmitted, picker.Text);
        await Frames(this, 2);
        Check(workspace.GetFormation(copy.Id).RequiredTacticId == original.RequiredTacticId, "Search did not select the requested technology.");
        Shortcut(editor, Key.Z);
        await Frames(this, 2);
        Check(workspace.GetFormation(copy.Id).RequiredTacticId == copy.RequiredTacticId, "Ctrl+Z did not restore the requirement.");
        sections.CurrentTab = sections.GetNode<Control>("阵位").GetIndex();
        await Frames(this, 3);
        var board = Find<FormationEditorPreview>(page, "FormationPositionEditor");
        if (copy.Positions.Length == 5 && copy.Positions[4] == new FormationPosition(4, BattleRank.Middle))
        {
            float x = 54 + (board.Size.X - 68) * 0.9f;
            board._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new(x, board.Size.Y / 2) });
            board._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = new(x, 40) });
            Check(workspace.GetFormation(copy.Id).Positions[4].Rank == BattleRank.Front, "Fifth column did not accept drag input.");
            await Picture("formation-positions");
            var capacity = Find<OptionButton>(sections.GetCurrentTabControl(), "FormationCapacity");
            capacity.Select(2);
            capacity.EmitSignal(OptionButton.SignalName.ItemSelected, 2);
            Check(workspace.GetFormation(copy.Id).OfficerCapacity == 3 && workspace.GetFormation(copy.Id).Positions.Length == 3,
                "Resizing did not keep positions and capacity together.");
            Shortcut(editor, Key.Z);
            Shortcut(editor, Key.Z);
            await Frames(this, 2);
            Check(workspace.GetFormation(copy.Id).Positions.SequenceEqual(copy.Positions), "Position undo did not restore all slots.");
        }
        Find<TabContainer>(page, "FormationPages").CurrentTab = 4;
        await Picture("formation-links");
        Press(page, "ShowReferences");
        await Until(() => editor.FindChild("EditorNavigator", true, false) is not null, Status);
        await Picture("references");
        Find<ConfirmationDialog>(editor, "EditorNavigator").EmitSignal(AcceptDialog.SignalName.Canceled);
        await Frames(this, 3);
        Press(editor, "UndoDraft");
        await Frames(this, 2);
        Check(workspace.Formations.Length == before && !workspace.HasChanges, "Undo left a related change.");
        Shortcut(editor, Key.Z, true);
        await Frames(this, 2);
        Check(workspace.Formations.Length == before + 1, "Redo lost the formation.");
        var tactics = tabs.GetChildren().OfType<TacticEditorPage>().Single();
        page.SelectObject(copy.Id);
        sections.CurrentTab = 4;
        Press(page, "OpenRequiredTactic");
        Check(tactics.SelectedId == copy.RequiredTacticId && tabs.CurrentTab == tactics.GetIndex(), "Technology link did not navigate.");
        await Picture("technology");
        Press(tactics, "TeachTactic");
        var teaching = Find<ConfirmationDialog>(editor, "BatchEdit");
        Check(teaching.GetOkButton().Disabled, "Teaching selected an officer without permission.");
        var first = Find<Tree>(teaching, "BatchResults").GetRoot().GetFirstChild();
        Check(first.GetCustomColor(4) == ContentEditorStyle.Muted, "Unselected preview looks active.");
        int learner = workspace.Officers.First().Id;
        Type(teaching, "BatchQuery", $"#{learner}");
        Press(teaching, "BatchSelectResults");
        Check(first.IsChecked(0) && first.GetCustomColor(4) != ContentEditorStyle.Muted, "Missing selected preview highlight.");
        await Picture("teach-technology");
        teaching.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Frames(this, 2);
        int techId = copy.RequiredTacticId!.Value;
        Check(workspace.Officers.Single(o => o.LearnedTactics.Contains(techId)).Id == learner, "Wrong officer learned the new technology.");
        Press(tactics, "OpenFormation" + copy.Id);
        Check(page.SelectedId == copy.Id && tabs.CurrentTab == page.GetIndex(), "Formation link did not navigate.");
        Press(editor, "UndoDraft");
        await Frames(this, 2);
        Check(!workspace.GetOfficer(learner).LearnedTactics.Contains(techId), "Undo did not revoke the grant.");
        var people = tabs.GetChildren().OfType<OfficerEditorPage>().Single();
        tabs.CurrentTab = people.GetIndex();
        Type(people, "OfficerSearch", "missing-entry");
        Check(people.SelectedId is null && Find<Button>(people, "CopyCatalogOfficer").Disabled, "Stale officer selection.");
        Type(people, "OfficerSearch", "");
        await Picture("officers");
        int selected = people.SelectedId!.Value;
        int leadership = workspace.GetOfficer(selected).Leadership;
        Press(people, "BatchOfficers");
        var batch = Find<ConfirmationDialog>(editor, "BatchEdit");
        Type(batch, "BatchValue", "2");
        await Picture("batch-officers");
        Check(!batch.GetOkButton().Disabled, Find<Label>(batch, "BatchSummary").Text);
        batch.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Frames(this, 2);
        Check(workspace.GetOfficer(selected).Leadership == leadership + 2, "Batch edit changed the wrong officer.");
        Shortcut(editor, Key.P, true);
        await Picture("review");
        Find<ConfirmationDialog>(editor, "EditorNavigator").EmitSignal(AcceptDialog.SignalName.Canceled);
        await Frames(this, 2);
        Press(editor, "UndoDraft");
        await Frames(this, 2);
        Check(workspace.GetOfficer(selected).Leadership == leadership, "Batch undo failed.");
        Press(people, "BatchOfficers");
        var tableBatch = Find<ConfirmationDialog>(editor, "BatchEdit");
        Press(tableBatch, "BatchTable");
        await Frames(this, 3);
        var tableDialog = Find<ConfirmationDialog>(tableBatch, "EditTable");
        var sheet = Find<TextEdit>(tableDialog, "TableText");
        Check(sheet.Text.StartsWith("ID\t名称\t统率", StringComparison.Ordinal), "Missing table template.");
        sheet.Text = $"ID\t统率\n{selected}\t88\n{selected}\t90";
        Press(tableDialog, "PreviewTable");
        Check(tableDialog.GetOkButton().Disabled && Find<Label>(tableDialog, "TableStatus").Text.Contains("重复"),
            "Duplicate table rows were accepted.");
        sheet.Text = $"ID\t统率\t武力\n{selected}\t{leadership + 5}\t83";
        await Frames(this, 2);
        Press(tableDialog, "PreviewTable");
        await Picture("table");
        Check(!tableDialog.GetOkButton().Disabled, "Table editing did not enable apply.");
        tableDialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Frames(this, 3);
        Check(workspace.GetOfficer(selected).Leadership == leadership + 5 && workspace.GetOfficer(selected).War == 83,
            "Table editing did not apply all columns.");
        Shortcut(editor, Key.Z);
        await Frames(this, 2);
        Check(workspace.GetOfficer(selected).Leadership == leadership, "Table undo failed.");
        Check(!File.Exists(workspace.PlayerDefinitionPath) && !File.Exists(workspace.PlayerOfficerPath),
            "Preview unexpectedly wrote player data.");
        if (OS.GetCmdlineUserArgs().Contains("--roundtrip"))
        {
            var layout = FormationLayout.Flip(copy, horizontal: true);
            Check(workspace.SetFormation(layout) is null, "Unexpected confirmation for a position change.");
            workspace.SetNavalPriority(copy.Id, 0);
            workspace.SetNavalTraining(copy.Id, techId, true);
            var person = workspace.GetOfficer(learner);
            workspace.SetOfficer(person with { LearnedTactics = [.. person.LearnedTactics, techId] });
            Press(editor, "CheckSharedData");
            await Until(() => !Find<Button>(editor, "SaveSharedData").Disabled, Status);
            Check(Status().Contains("检查通过") && !File.Exists(workspace.PlayerDefinitionPath) &&
                !File.Exists(workspace.PlayerOfficerPath), "Read-only validation failed. " + Status());
            Press(editor, "SaveSharedData");
            await Until(() => !Find<Button>(editor, "SaveSharedData").Disabled, Status);
            Check(!workspace.HasChanges && !workspace.History.CanUndo, "Save left dirty state. " + Status());
            await Task.Run(() => VerifyPublishedDraft(layout, techId, learner));
        }
        editor.QueueFree();
        await Frames(this, 4);
    }

    private async Task VerifyPublishedDraft(FormationRule copy, int techId, int learner)
    {
        var player = _paths.ForContent(_root);
        var reopened = await SharedDataEditorWorkspace.OpenAsync(player);
        Check(reopened.GetOfficer(learner).LearnedTactics.Contains(techId) && !reopened.HasChanges,
            "The saved grant was lost on reopen.");
        var catalog = await ContentCatalogFiles.LoadAsync(_root, player: player);
        foreach (var entry in catalog.Scenarios)
        {
            var scenario = await ScenarioContentFiles.LoadScenarioAsync(PackageFiles.Resolve(_root, entry.Package), player: player);
            var ship = scenario.Military!.Formations.Single(f => f.Id == copy.Id);
            Check(ship.RequiredTacticId == techId && ship.AutomaticTacticLearningId == copy.AutomaticTacticLearningId &&
                ship.Positions.SequenceEqual(copy.Positions) && scenario.OriginalAi.Military.NavalPriority.First() == copy.Id &&
                scenario.Military.CompanionCombat!.NavalTraining.Single(t => t.FormationId == copy.Id).LearnedTacticIds.SequenceEqual([techId]),
                $"Scenario {entry.Id} lost ship or technology edits.");
        }
        GD.Print($"AUTHORING_ROUNDTRIP_OK scenarios={reopened.ScenarioCount} formation={copy.Id} technology={techId}");
    }

    private async Task Scenario()
    {
        var editor = new ScenarioEditor { Player = _paths.ForContent(_root), Closed = () => { } };
        AddChild(editor);
        string Status() => Find<Label>(editor, "ScenarioEditorStatus").Text;
        await Until(() => !Find<Button>(editor, "SaveScenario").Disabled, Status);
        await Picture("scenario");
        var tabs = Find<TabContainer>(editor, "ScenarioEditorPages");
        tabs.CurrentTab = tabs.GetNode<Control>("剧本设置").GetIndex();
        await Picture("scenario-settings");
        Press(editor, "ShowRuleSources");
        var sources = Find<ConfirmationDialog>(editor, "RuleSources");
        var loyalty = Find<OptionButton>(sources, "ScenarioLoyaltySource");
        int selected = 1 - loyalty.Selected;
        loyalty.Select(selected);
        loyalty.EmitSignal(OptionButton.SignalName.ItemSelected, selected);
        Check(!sources.GetOkButton().Disabled, "A rule source change was ignored.");
        await Picture("rule-sources");
        sources.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Frames(this, 3);
        Check(!Find<Button>(editor, "UndoDraft").Disabled, "A valid rule source change was not applied.");
        Shortcut(editor, Key.Z);
        await Frames(this, 2);
        tabs.CurrentTab = tabs.GetNode<Control>("据点").GetIndex();
        await Picture("settlements");
        Press(editor, "BatchSettlements");
        var batch = Find<ConfirmationDialog>(editor, "BatchEdit");
        Type(batch, "BatchValue", "5");
        Type(batch, "BatchQuery", "都市");
        Press(batch, "BatchSelectResults");
        await Picture("batch-settlements");
        batch.EmitSignal(AcceptDialog.SignalName.Canceled);
        await Frames(this, 2);
        Check(Find<Button>(editor, "UndoDraft").Disabled, "Cancel created a history step.");
        tabs.CurrentTab = tabs.GetNode<Control>("武将安置").GetIndex();
        await Picture("placement");
        Press(editor, "BatchScenarioOfficers");
        batch = Find<ConfirmationDialog>(editor, "BatchEdit");
        var group = Find<OptionButton>(batch, "BatchGroup");
        group.Select(1);
        group.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
        await Picture("batch-training");
        batch.EmitSignal(AcceptDialog.SignalName.Canceled);
        await Frames(this, 2);
        tabs.CurrentTab = tabs.GetNode<Control>("完整初始状态").GetIndex();
        await Frames(this, 3);
        var raw = Find<CodeEdit>(editor, "ScenarioJson");
        string document = raw.Text;
        Check(raw.GetLineCount() > 300 && raw.GuttersDrawLineNumbers, "Missing initial state or line numbers.");
        Shortcut(editor, Key.F);
        var query = Find<LineEdit>(editor, "ScenarioJsonSearch");
        Check(query.HasFocus(), "Ctrl+F did not focus JSON search.");
        Type(editor, "ScenarioJsonSearch", "settlements");
        Press(editor, "ScenarioJsonNext");
        Check(raw.GetSelectedText() == "settlements", "Cannot select the requested JSON field.");
        int line = raw.GetCaretLine();
        raw.FoldLine(line);
        Check(raw.IsLineFolded(line), "JSON array cannot be folded.");
        Type(editor, "ScenarioJsonSearch", "soldiers");
        Press(editor, "ScenarioJsonNext");
        Check(!raw.IsLineFolded(line) && raw.GetSelectedText() == "soldiers", "Search failed within a folded section.");
        int first = raw.GetCaretLine();
        Press(editor, "ScenarioJsonNext");
        Check(raw.GetCaretLine() > first, "Next match did not move.");
        Press(editor, "ScenarioJsonPrevious");
        Check(raw.GetCaretLine() == first, "Previous match did not move.");
        await Picture("scenario-json");
        Type(editor, "ScenarioJsonSearch", ":12");
        Press(editor, "ScenarioJsonNext");
        Check(raw.GetCaretLine() == 11, "Line navigation failed.");
        raw.Text = "{\n  \"中文\": ?\n}";
        raw.EmitSignal(TextEdit.SignalName.TextChanged);
        Press(editor, "ApplyScenarioJson");
        Check(raw.GetCaretLine() == 1 && raw.GetCaretColumn() == 8 && Status().Contains("第 2 行第 9 列"),
            $"Wrong error position {raw.GetCaretLine()} {raw.GetCaretColumn()}. {Status()}");
        Press(editor, "DiscardScenarioJson");
        Check(raw.Text == document, "Discard did not restore the current draft.");
        raw.Text += "\n";
        raw.EmitSignal(TextEdit.SignalName.TextChanged);
        Press(editor, "ApplyScenarioJson");
        await Frames(this, 3);
        Check(Status().Contains("已应用") && Find<Button>(editor, "UndoDraft").Disabled, "No-op JSON created a change. " + Status());
        editor.QueueFree();
        await Frames(this, 4);
    }

    private async Task Portrait()
    {
        var editor = new PortraitEditor { Player = _paths.ForContent(_root), PackRoot = _paths.PortraitPack,
            Service = _textures, Closed = () => { } };
        AddChild(editor);
        await Until(() => !Find<Button>(editor, "CopyFraming").Disabled, () => "Portrait editor");
        Press(editor, "CopyFraming");
        Press(editor, "PasteFraming");
        await Picture("portrait");
        editor.QueueFree();
        await Frames(this, 4);
    }

    private async Task Map()
    {
        var editor = new MapEditor { Player = _paths.ForContent(_root), Closed = () => { } };
        AddChild(editor);
        await Until(() => !Find<Button>(editor, "SaveMap").Disabled, () => Find<Label>(editor, "MapEditorStatus").Text);
        var canvas = Find<MapEditorCanvas>(editor, "MapEditorCanvas");
        var sample = canvas.Workspace.Map.Cells[0];
        int other = Array.FindIndex(canvas.Workspace.Map.Cells, c => c.Terrain != sample.Terrain);
        var origin = new MapCell(other % canvas.Workspace.Map.Width, other / canvas.Workspace.Map.Width);
        canvas.Focus(origin);
        if (DisplayServer.GetName() != "headless") await Frames(this, 90);
        canvas.Fill!.Invoke(origin);
        await Picture("fill");
        Check(canvas.FillPreview?.Count > 0 && !canvas.Workspace.HasChanges, "Fill preview modified the draft.");
        var confirmation = Find<ConfirmationDialog>(editor, "MapFillPreview");
        Check(confirmation.Position.X + confirmation.Size.X <= canvas.GlobalPosition.X, "Fill prompt obscures the map.");
        var tools = Find<HBoxContainer>(editor, "MapViewportTools");
        if (tools.GetParent<HFlowContainer>().Size.X >= 708)
            Check(tools.GetParent<HFlowContainer>().GetLineCount() == 1, "Viewport tools wrap at standard width.");
        confirmation.EmitSignal(AcceptDialog.SignalName.Canceled);
        await Frames(this, 2);
        Check(canvas.FillPreview is null && !canvas.Workspace.CanUndo, "Cancel left a map edit.");
        editor.QueueFree();
        await Frames(this, 6);
    }
}
