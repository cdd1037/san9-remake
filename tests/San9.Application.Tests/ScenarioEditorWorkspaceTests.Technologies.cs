using San9.Application.Authoring;
using San9.Application.Presentation;
using San9.Content.Mods;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class ScenarioTechnologyEditorTests : ScenarioEditorFixture
{
    private async Task CreateTechnologyScenario()
    {
        var source = TacticScenario();
        var land = new FormationRule(100, 10, 0, 10000, 5, new(1, 1), TravelMode.Land);
        var ship = land with { Id = 200, TravelMode = TravelMode.Water };
        await Create(source with
        {
            Military = source.Military! with
            {
                Formations = [land, ship, ship with
                {
                    Id = 201, RequiredTacticId = 7002, AutomaticTacticLearningId = 7002, CaptureTacticLearningId = 7000,
                    Tactics = new FormationTactics(10, 1, [], [7003]) { AutomaticOpportunityChance = 10 }
                }],
                BasicNavalFormationId = 200,
                CompanionCombat = new(null, null, [new(201, [7002])], null, [], null),
                Tactics = [.. source.Military.Tactics.Select(t => t.Id is 7002 or 7003 ? t with { CompatibleFormations = [201] } : t)]
            },
            AiPolicy = source.AiPolicy with { Military = new() { NavalPriority = [201] } },
            Information = source.Information with { Formations = [new(100, "陆阵"), new(200, "走舸"), new(201, "楼船")] }
        });
    }

    [Fact]
    public async Task RuleSourcesKeepExplicitEqualValuesAndRemoveOnlyChosenGroupsAfterValidation()
    {
        await CreateTechnologyScenario();
        var original = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var rules = original.Definitions.Military!;
        var local = rules with { DefensiveTacticChance = 22 };
        original.Update(original.Document with { DefinitionOverrides = original.Document.DefinitionOverrides with
        {
            Military = new(local), OfficerGrowth = new(original.Definitions.OfficerGrowth)
        } });
        await original.SaveAsync();
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var ship = await shared.CopyFormationWithTechnologyAsync(201);
        var blocked = await Assert.ThrowsAsync<InvalidDataException>(() => shared.SaveAsync());
        Assert.Contains("规则来源", blocked.Message);
        Assert.Contains(ScenarioId, blocked.Message);
        Assert.Contains(shared.GetFormationCatalog(ship.Id).Name, blocked.Message);
        Assert.False(File.Exists(shared.PlayerDefinitionPath));
        Assert.Contains(original.IndependentRules(), entry => entry.Key == "Military" && entry.WhenInherited.Contains("22"));
        Assert.Contains(original.IndependentRules(), entry => entry.Key == "OfficerGrowth" && entry.WhenInherited.Contains("相同"));
        var before = original.Document;
        Assert.Throws<InvalidDataException>(() => original.SetRuleSources(256, 4, ["Military"]));
        Assert.Throws<InvalidDataException>(() => original.SetRuleSources(50, 0, []));
        Assert.Throws<InvalidDataException>(() => original.SetRuleSources(50, 1, ["unknown"]));
        Assert.Same(before, original.Document);
        Assert.False(original.History.CanUndo);
        original.SetRuleSources(original.SharedDefaultLoyalty, null, ["Military"]);
        Assert.Null(original.Document.DefinitionOverrides.Military);
        Assert.NotNull(original.Document.DefinitionOverrides.OfficerGrowth);
        Assert.Equal(original.SharedDefaultLoyalty, original.Document.DefinitionOverrides.DefaultLoyalty?.Value);
        Assert.True(original.History.Undo());
        Assert.Same(before, original.Document);
        Assert.True(original.History.Redo());
        await original.SaveAsync();
        await shared.SaveAsync();
        shared.SetDefaultLoyalty(85);
        shared.SetFoodExchangeRate(13);
        await shared.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal(original.SharedDefaultLoyalty, reopened.Definitions.DefaultLoyalty);
        Assert.Equal(13, reopened.Definitions.FoodExchangeRate);
        Assert.Contains(reopened.Definitions.Military!.Formations, f => f.Id == ship.Id);
        reopened.SetRuleSources(null, 5, ["OfficerGrowth"]);
        Assert.Equal(85, reopened.Definitions.DefaultLoyalty);
        Assert.Equal(5, reopened.Definitions.FoodExchangeRate);
        Assert.Empty(reopened.IndependentRules());
    }

    [Fact]
    public async Task RelatedEntriesDistinguishDirectionRoleAndUnsavedDraftChanges()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var relations = await editor.RelatedEntriesAsync(DefinitionKind.Tactic, 7002);
        var ship = Assert.Single(relations, e => e.Page == "阵形" && e.Id == 201);
        Assert.True(ship.CanOpen);
        Assert.Contains("被引用 · 出征所需技术", ship.Detail);
        Assert.Contains("引用 · 兵法适配", ship.Detail);
        Assert.Contains("水军训练", ship.Detail);
        Assert.False(editor.HasChanges);
        Assert.False(editor.History.CanUndo);
        var copy = await editor.CopyFormationWithTechnologyAsync(201);
        int tech = copy.RequiredTacticId!.Value;
        editor.SetOfficer(editor.GetOfficer(1) with { LearnedTactics = [tech] });
        var links = await editor.RelatedEntriesAsync(DefinitionKind.Tactic, tech);
        Assert.Contains(links, e => e.Page == "阵形" && e.Id == copy.Id && e.Change == DraftChange.Added);
        Assert.Contains(links, e => e.Page == "武将" && e.Id == 1 && e.Change == DraftChange.Edited);
        Assert.DoesNotContain(links, e => e.Page == "阵形" && e.Id == 201);
        Assert.Contains(await editor.RelatedEntriesAsync(DefinitionKind.Officer, 1),
            e => e.Page == "剧本" && !e.CanOpen && e.Detail.Contains("武将安置"));
        Assert.True(editor.History.Undo());
        Assert.DoesNotContain(await editor.RelatedEntriesAsync(DefinitionKind.Tactic, tech), e => e.Page == "武将");
        Assert.True(editor.History.Undo());
        Assert.DoesNotContain(editor.DirectoryEntries(), e => e.Change != DraftChange.None);
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.RelatedEntriesAsync(DefinitionKind.Tactic, tech));
    }

    [Fact]
    public async Task IndependentTechnologySurvivesPublicationAndGatesTheDraftAndFinalOrder()
    {
        await CreateTechnologyScenario();
        var library = new ModLibrary(_storage.UserRoot);
        var plan = library.Resolve();
        var player = new PlayerContentPaths(_root, library.Workspace(plan.Profile));
        string images = Path.Combine(library.Workspace(plan.Profile), "gallery");
        var editor = await SharedDataEditorWorkspace.OpenAsync(player, sharedIllustrationRoot: images);
        Assert.Equal(7002, Assert.Single(editor.FormationTacticChoices(FormationTacticRole.Deployment)).Id);
        var initial = editor.Definitions;
        var ship = await editor.CopyFormationWithTechnologyAsync(201);
        int tech = ship.RequiredTacticId!.Value;
        Assert.NotEqual(7002, tech);
        Assert.Equal(tech, ship.AutomaticTacticLearningId);
        Assert.Equal(7000, ship.CaptureTacticLearningId);
        Assert.Equal(ship.Id, Assert.Single(editor.GetTactic(tech).CompatibleFormations));
        Assert.Equal(201, Assert.Single(editor.GetTactic(7002).CompatibleFormations));
        Assert.Contains(ship.Id, editor.GetTactic(7003).CompatibleFormations);
        Assert.Empty(editor.NavalTraining(ship.Id));
        Assert.DoesNotContain(ship.Id, editor.NavalPriority);
        Assert.True(editor.History.Undo());
        Assert.Same(initial, editor.Definitions);
        Assert.True(editor.History.Redo());
        editor.ImportFormationPattern(ship.Id, "船纹", new(2, 1, 1, [128, 255]));
        var picture = Assert.Single(editor.Illustrations!.Pack.Images);
        editor.SetNavalPriority(ship.Id, 0);
        editor.SetNavalTraining(ship.Id, tech, true);
        editor.SetOfficer(editor.GetOfficer(1) with { LearnedTactics = [7002] });
        editor.SetOfficer(editor.GetOfficer(2) with { LearnedTactics = [tech] });
        await editor.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(player);
        Assert.Equal(tech, reopened.GetFormation(ship.Id).RequiredTacticId);
        Assert.Equal(new[] { ship.Id, 201 }, reopened.NavalPriority);
        Check(await ScenarioContentFiles.LoadScenarioAsync(Package, player: player), ship.Id, tech, $"user/{picture.Id}");

        const string mod = "example.ship";
        await library.PublishAsync(_root, plan, new(mod, "独立船型", "1.0.0"));
        using var overlay = await library.ComposeAsync(_root, library.Plan("play", new([mod])));
        // The minimal scenario fixture has no texture manifest. Read the published mod artwork at its package location.
        var artwork = await TexturePackageFiles.LoadModIllustrationsAsync(Path.Combine(overlay.ContentRoot, "shared", "textures"));
        var asset = Assert.Single(artwork.Assets);
        Assert.Equal($"mod/{mod}/{picture.Id}", asset.Id);
        Assert.Equal(1, asset.File.Channels);
        Assert.True(File.Exists(artwork.ImageSources[asset.Path]));
        Check(await ScenarioContentFiles.LoadScenarioAsync(Path.Combine(overlay.ContentRoot, "scenario")),
            ModPatches.StableId($"{mod}:formation.{ship.Id}"), ModPatches.StableId($"{mod}:tactic.{tech}"), asset.Id);

        static void Check(ScenarioInitialState scenario, int shipId, int techId, string key)
        {
            Assert.Equal(key, scenario.Information.Formations.Single(f => f.Id == shipId).Presentation!.PatternKey);
            Assert.Equal(shipId, scenario.AiPolicy.Military.NavalPriority[0]);
            Assert.Equal(techId, scenario.Military!.Formations.Single(f => f.Id == shipId).AutomaticTacticLearningId);
            Assert.Equal(techId, Assert.Single(scenario.Military.CompanionCombat!.NavalTraining.Single(n => n.FormationId == shipId).LearnedTacticIds));
            var session = GameSession.Start(scenario, 42);
            var draft = new DeploymentDraft(session.View, 1);
            Assert.True(draft.SetMembers([1]));
            Assert.True(draft.SetFormation(201, true));
            Assert.False(draft.SetFormation(shipId, true));
            var command = new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], 50, 100,
                new(MilitaryOrderKind.Move, new(12, 7), null)) { NavalFormationId = shipId };
            Assert.Equal(CommandRejection.MissingFormationTactic, session.Execute(new("player"), command).Submission.Rejection);
            Assert.True(draft.SetMembers([2]));
            Assert.False(draft.SetFormation(201, true));
            Assert.True(draft.SetFormation(shipId, true));
            Assert.True(session.Execute(new("player"), command with { OfficerIds = [2], CommandId = Guid.NewGuid() }).Submission.Accepted);
        }
    }

    [Fact]
    public async Task RestoreFormationRestoresItsOwnTrainingAndPriorityInOneStepEvenAfterSaving()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var other = await editor.CopyFormationWithTechnologyAsync(201);
        int tech = other.RequiredTacticId!.Value;
        editor.SetNavalPriority(other.Id, 0);
        editor.SetNavalTraining(other.Id, tech, true);
        editor.SetNavalTraining(201, 7002, false);
        editor.SetNavalTraining(201, tech, true);
        editor.SetFormation(editor.GetFormation(201) with { RequiredTacticId = tech });
        await editor.SaveAsync();
        var saved = editor.Definitions;
        Assert.Null(editor.RestoreFormation(201));
        Assert.Equal<int>([201, other.Id], editor.NavalPriority);
        Assert.Equal<int>([7002], editor.NavalTraining(201));
        Assert.Equal<int>([tech], editor.NavalTraining(other.Id));
        Assert.Equal(7002, editor.GetFormation(201).RequiredTacticId);
        Assert.True(editor.History.Undo());
        Assert.Same(saved, editor.Definitions);
        Assert.False(editor.HasChanges);
        Assert.True(editor.History.Redo());
        editor.RestoreFormation(other.Id);
        Assert.Equal<int>([201], editor.NavalPriority);
        Assert.Empty(editor.NavalTraining(other.Id));
        await editor.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Equal<int>([201], reopened.NavalPriority);
        Assert.Equal<int>([7002], reopened.NavalTraining(201));
    }

    [Fact]
    public async Task EditingAnUnillustratedShipProjectsItsBoardAndListsEachChangeByPosition()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Null(editor.GetFormationCatalog(201).Presentation);
        var ship = FormationLayout.Resize(editor.GetFormation(201), 2);
        editor.SetFormation(FormationLayout.Move(ship, 1, new(4, BattleRank.Front)));
        var row = Assert.Single(editor.DirectoryEntries(), e => e.Page == "阵形" && e.Id == ship.Id);
        Assert.Contains("阵位 2", row.Difference);
        Assert.Contains("前排第5列", row.Difference);
        var presentation = editor.GetFormationCatalog(201).Presentation!;
        Assert.Equal(5, presentation.Columns);
        Assert.Equal(new FormationSlot(4, 0), presentation.Slots[1]);
        editor.SetFormation(ship);
        editor.RestoreFormation(201);
        Assert.Null(editor.GetFormationCatalog(201).Presentation);
        Assert.False(editor.HasChanges);
        Assert.True(editor.History.Undo());
        await editor.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Equal(2, reopened.GetFormationCatalog(201).Presentation!.Slots.Length);
    }

    [Fact]
    public async Task OrdinaryCopyKeepsItsPrerequisiteUntilExplicitlyReassignedOrCleared()
    {
        await CreateTechnologyScenario();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var copy = await editor.CreateFormationAsync(201);
        var alternative = await editor.CreateTacticAsync(7002);
        editor.SetTactic(editor.GetTactic(7002) with { CompatibleFormations = [201] });
        Assert.Equal(7002, editor.GetFormation(copy.Id).RequiredTacticId);
        Assert.Throws<InvalidDataException>(() => editor.SetFormation(copy with { RequiredTacticId = 7000 }));
        Assert.Throws<InvalidDataException>(() => editor.SetNavalTraining(copy.Id, 7003, true));
        editor.SetFormation(copy with { RequiredTacticId = alternative.Id });
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.DeleteTacticAsync(alternative.Id));
        editor.SetFormation(copy with { RequiredTacticId = null });
        Assert.Equal(7002, editor.GetFormation(copy.Id).AutomaticTacticLearningId);
        await editor.DeleteTacticAsync(alternative.Id);
        await editor.SaveAsync();
        Assert.Null((await SharedDataEditorWorkspace.OpenAsync(Player)).GetFormation(copy.Id).RequiredTacticId);
    }
}
