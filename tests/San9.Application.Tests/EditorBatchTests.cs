using San9.Application.Authoring;

namespace San9.Application.Tests;

public sealed partial class ScenarioTechnologyEditorTests
{
    [Fact]
    public async Task PastedTablesSupportSortingSparseColumnsAndOneAtomicUndo()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var before = editor.OfficerCatalog;
        var field = editor.OfficerBatchFields().First(f => !f.IsToggle);
        var table = field.Table([2, 1]);
        Assert.Empty(table.Preview(table.Template).Rows);
        Assert.Throws<InvalidDataException>(() => field.Table([]));
        Assert.Throws<InvalidDataException>(() => field.Table([1, 99001]));
        foreach (var invalid in new[]
        {
            "ID\t武力\n1\t55\n2\t-1", "ID\t武力\n1\t55\n1\t61", "ID\t武力\n3\t51",
            "ID\t名称\t武力\n1\t姓名不对\t35", "ID\t武力\t武力\n1\t5\t6", "武力\n60",
            "ID\t属性\n1\t23", "ID\t武力\n1\t=1+2", "ID\t武力\n1\t", "ID\t武力\n1\t1\t2"
        })
            Assert.Throws<InvalidDataException>(() => table.Preview(invalid).Apply());
        var preview = table.Preview("\uFEFF政治\tID\t武力\r\n78\t2\t\r\n89\t1\t91\r\n");
        Assert.Equal([2, 1], preview.Rows.Select(r => r.Id));
        Assert.Contains("武力 60 → 91", preview.Rows[1].Difference);
        Assert.Same(before, editor.OfficerCatalog);
        Assert.False(editor.History.CanUndo);
        preview.Apply();
        Assert.Equal(91, editor.GetOfficer(1).War);
        Assert.Equal(89, editor.GetOfficer(1).Politics);
        Assert.Equal(50, editor.GetOfficer(2).War);
        Assert.Equal(78, editor.GetOfficer(2).Politics);
        Assert.Throws<InvalidDataException>(preview.Apply);
        Assert.True(editor.History.Undo());
        Assert.Same(before, editor.OfficerCatalog);
        Assert.False(editor.History.CanUndo);
        Assert.Throws<InvalidDataException>(() => table.Preview(table.Template));
        editor.SetOfficer(editor.GetOfficer(1) with { Name = "=测试\t名称" });
        var safe = editor.OfficerBatchFields().First().Table([1]);
        Assert.Contains("\t'=测试 名称\t", safe.Template);
        Assert.Empty(safe.Preview(safe.Template).Rows);
    }

    [Fact]
    public async Task PastedSettlementValuesRespectDependentFieldsRegardlessOfColumnOrder()
    {
        await Create(G01ScenarioTests.Fixture());
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var before = editor.Document;
        var table = editor.SettlementBatchFields().First().Table([1, 2]);
        Assert.Empty(table.Preview(table.Template).Rows);
        Assert.Throws<InvalidDataException>(() => table.Preview("ID\t士气\t兵力\n2\t0\t0\n1\t90\t0"));
        var preview = table.Preview("ID\t兵力\n1\t0\n2\t0");
        Assert.All(preview.Rows, r => Assert.Contains("士气 50 → 0", r.Difference));
        Assert.Same(before, editor.Document);
        preview.Apply();
        editor.SettlementBatchFields().First().Table([1]).Preview("ID\t士气\t兵力\n1\t85\t15").Apply();
        Assert.Equal(85, editor.Document.Settlements.Single(t => t.Id == 1).Morale);
        Assert.Equal(0, editor.Document.Settlements.Single(t => t.Id == 2).Morale);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal(15u, reopened.Document.Settlements.Single(t => t.Id == 1).Soldiers);
        Assert.Equal(85, reopened.Document.Settlements.Single(t => t.Id == 1).Morale);
    }

    [Fact]
    public async Task SharedBatchPreviewsDoNotMutateAndApplyAsOneRevision()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var fields = editor.OfficerBatchFields();
        var war = fields.Single(f => f.Name == "武力");
        var invalid = war.Preview(BatchOperation.Add, -55);
        Assert.False(invalid.Rows.Single(r => r.Id == 1).Invalid);
        Assert.True(invalid.Rows.Single(r => r.Id == 2).Invalid);
        Assert.Throws<InvalidDataException>(() => invalid.Apply([1, 2]));
        Assert.Throws<InvalidDataException>(() => invalid.Apply([1, -1]));
        Assert.Throws<InvalidDataException>(() => war.Preview(BatchOperation.Set, long.MaxValue).Apply([1]));
        Assert.False(editor.History.CanUndo);
        Assert.False(editor.HasChanges);
        var preview = war.Preview(BatchOperation.Percent, 125);
        Assert.Equal("63", preview.Rows.Single(r => r.Id == 2).After);
        preview.Apply([1, 2, 2]);
        Assert.Equal(75, editor.GetOfficer(1).War);
        Assert.Equal(63, editor.GetOfficer(2).War);
        Assert.Equal([1, 2], editor.DirectoryEntries().Where(e => e.Change == DraftChange.Edited).Select(e => e.Id!.Value));
        Assert.Throws<InvalidDataException>(() => preview.Apply([3]));
        Assert.True(editor.History.Undo());
        Assert.False(editor.HasChanges);
        Assert.Throws<InvalidDataException>(() => preview.Apply([1]));
        Assert.True(editor.History.Redo());
        await editor.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Equal(63, reopened.GetOfficer(2).War);
        Assert.Equal(40, reopened.GetOfficer(3).War);
    }

    [Fact]
    public async Task ScenarioBatchChangesOnlyTheSelectedOverrideAndPreservesHiddenTactics()
    {
        var fixture = TacticScenario();
        var person = fixture.Officers[0];
        fixture.Officers[0] = person with { State = person.State with { LearnedTactics = [7001, 7004] } };
        await Create(fixture);
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var before = editor.Document;
        var placement = before.Officers.Single(o => o.Id == 1);
        var pinned = placement with { Overrides = placement.Overrides with { War = new(editor.OfficerProfile(1).War) } };
        editor.Update(before with { Officers = before.Officers.Select(p => p.Id == 1 ? pinned : p).ToArray() });
        var fields = editor.OfficerBatchFields();
        Assert.DoesNotContain(fields, f => f.Name.Contains("7001"));
        var tech = fields.Single(f => f.IsToggle && f.Name.Contains("7002"));
        tech.Preview(BatchOperation.Set, 1).Apply([1, 2]);
        Assert.Equal([7001, 7002, 7004], editor.OfficerProfile(1).LearnedTactics);
        Assert.Same(pinned.Overrides.War, editor.Document.Officers.Single(p => p.Id == 1).Overrides.War);
        Assert.True(editor.History.Undo());
        Assert.Same(pinned, editor.Document.Officers.Single(p => p.Id == 1));
        Assert.True(editor.History.Redo());
        editor.OfficerBatchFields().Single(f => f.Name == "政治").Preview(BatchOperation.Set, 55).Apply([1, 2]);
        Assert.Equal(55, editor.OfficerProfile(2).Politics);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal([7001, 7002, 7004], reopened.OfficerProfile(1).LearnedTactics);
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.DoesNotContain(7002, shared.GetOfficer(1).LearnedTactics);
        Assert.Equal(100, shared.GetOfficer(2).Politics);
    }

    [Fact]
    public async Task SettlementBatchShowsLinkedMoraleAndChecksEveryCapacityBeforeApplying()
    {
        await Create(G01ScenarioTests.Fixture());
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.EditSettlement(1, p => p with { SoldierCapacity = 200 });
        var fields = editor.SettlementBatchFields();
        var troops = fields.Single(f => f.Name == "兵力");
        var before = editor.Document;
        Assert.Throws<InvalidDataException>(() => troops.Preview(BatchOperation.Add, 101).Apply([2, 1]));
        Assert.Same(before, editor.Document);
        var clear = troops.Preview(BatchOperation.Set, 0);
        Assert.All(clear.Rows, r => Assert.Contains("50 → 0", r.Note));
        clear.Apply([1, 2]);
        Assert.All(editor.Document.Settlements, s => Assert.Equal(0, s.Morale));
        var next = editor.SettlementBatchFields();
        Assert.Throws<InvalidDataException>(() => next.Single(f => f.Name == "士气").Preview(BatchOperation.Set, 30).Apply([1, 2]));
        var fill = next.Single(f => f.Name == "兵力").Preview(BatchOperation.Fill, 0);
        Assert.All(fill.Rows, r => Assert.Contains("0 → 70", r.Note));
        fill.Apply([1, 2]);
        Assert.All(editor.Document.Settlements, s => { Assert.Equal(s.SoldierCapacity, s.Soldiers); Assert.Equal(70, s.Morale); });
        Assert.True(editor.History.Undo());
        Assert.True(editor.History.Undo());
        Assert.Same(before, editor.Document);
    }
}
