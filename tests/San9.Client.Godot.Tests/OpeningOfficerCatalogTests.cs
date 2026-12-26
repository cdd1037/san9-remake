using San9.Application.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Client.Godot.Tests;

public sealed class OpeningOfficerCatalogTests
{
    [Fact]
    public void OpeningActionsExplainUnavailableCandidatesAndOnlyCreationRequiresAnEmptyCity()
    {
        var source = new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, "opening", 190, 1, 1, 5,
            [new(5, "player", 5, 100)], [new(15, "city", 5, 0, 0, 0, 100, 100, 0, []) { Kind = SettlementKind.City }], [], [])
            { NaturalDeathsEnabled = true };
        NewGameDraft Draft() => new(source, new(TextCatalog.CurrentSchemaVersion, []), new Dictionary<string, string>());
        string? Reason(OpeningAction action) => ForceSelectionView.SetupUnavailable(OpeningAvailability.From(Draft()), action);
        Assert.Contains("待部署", Reason(OpeningAction.Manual));
        Assert.Contains("待部署", Reason(OpeningAction.Random));
        var officer = OfficerDefaults.Create(1001) with { BirthYear = 189, AppearanceYear = 203 };
        source = source with { OfficerCatalog = new[] { officer }.ToDictionary(p => p.Id) };
        Assert.Contains("出生年", Reason(OpeningAction.Create));
        Assert.Contains("随机部署", Reason(OpeningAction.Manual));
        Assert.Null(Reason(OpeningAction.Random));
        Assert.NotNull(Reason(OpeningAction.Cancel));
        var deployment = OpeningOfficerCatalog.Pages(source, Draft().Text, OpeningAction.Manual)[0];
        Assert.DoesNotContain(deployment.Columns, c => c.Id == "destination");
        Assert.Contains(deployment.Columns, c => c.Id == "appearance-year");
        Assert.Contains(OpeningOfficerCatalog.Pages(source, Draft().Text, OpeningAction.Cancel)[0].Columns, c => c.Id == "destination");
        Assert.Equal("203年", OpeningOfficerCatalog.Cell(officer, "appearance-year").Text);
        source = source with { NaturalDeathsEnabled = false };
        Assert.Null(Reason(OpeningAction.Manual));
        Assert.Null(Reason(OpeningAction.Random));
        Assert.Contains("空白都市", Reason(OpeningAction.Create));
        source = source with { Settlements = [source.Settlements[0] with { OwnerId = null }] };
        Assert.Null(Reason(OpeningAction.Create));
    }

    [Fact]
    public void SummaryAndTacticsPagesKeepLearningMasteryAndProficiencyIndependent()
    {
        var person = OfficerDefaults.Create(117) with
        {
            Name = "新甲", Surname = "新", LearnedTactics = [23, 27],
            MasteredCategories = [7], TacticProficiencies = [10, 20, 30, 40, 50, 60, 70, 80, 90]
        };
        Assert.Equal("新甲", OpeningOfficerCatalog.Cell(person, "name").Text);
        Assert.Equal(2, OpeningOfficerCatalog.Cell(person, "learned").Number);
        Assert.Equal(80, OpeningOfficerCatalog.Cell(person, "proficiency.7").Number);
        Assert.Equal("☆", OpeningOfficerCatalog.Cell(person, "mastery.7").Text);
        Assert.Equal("○", OpeningOfficerCatalog.Cell(person, "tactic.23").Text);
        Assert.Equal("", OpeningOfficerCatalog.Cell(person, "tactic.24").Text);
        Assert.Equal("", OpeningOfficerCatalog.Cell(person, "mastery.8").Text);
        Assert.Equal("○", OpeningOfficerCatalog.Cell(person, "tactic.27").Text);
    }
}
