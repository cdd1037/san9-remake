using San9.Client.Godot;

namespace San9.Client.Godot.Tests;

public sealed class ClientOptionsTests
{
    [Fact]
    public void ProfilesWorkForEditorAndRecoveryRequiresNoProfile()
    {
        var options = ClientOptions.Parse(["--mod-profile", "author", "--map-editor"], Environment.CurrentDirectory);
        Assert.Equal("author", options.ModProfile);
        Assert.False(options.ShowStartupNotices);
        Assert.False(options.NoMods);
        Assert.True(ClientOptions.Parse(["--no-mods"], Environment.CurrentDirectory).NoMods);
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--mod-profile", "author", "--no-mods"], Environment.CurrentDirectory));
    }

    [Fact]
    public void ScenarioEditorChoosesAScenarioAndRejectsOtherStartupModes()
    {
        var options = ClientOptions.Parse(["--scenario-editor", "--scenario", "custom"], Environment.CurrentDirectory);
        Assert.True(options.ScenarioEditor); Assert.Equal("custom", options.ScenarioId);
        Assert.False(options.ShowStartupNotices);
        foreach (string other in new[] { "--officer-editor", "--shared-data-editor", "--map-smoke", "--text-smoke" })
            Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--scenario-editor", other], Environment.CurrentDirectory));
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--scenario-editor", "--content-package", "package"], Environment.CurrentDirectory));
    }

    [Fact]
    public void SharedDataEditorCanChooseAReferenceWithoutStartingAWorld()
    {
        var options = ClientOptions.Parse(["--shared-data-editor", "--scenario", "custom"], Environment.CurrentDirectory);
        Assert.True(options.SharedDataEditor); Assert.Equal("custom", options.ScenarioId);
        Assert.False(options.ShowStartupNotices);
        Assert.False(options.RequiresWorldVerification); Assert.False(options.OfficerEditor);
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--shared-data-editor", "--officer-editor"], Environment.CurrentDirectory));
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--shared-data-editor", "--map-smoke"], Environment.CurrentDirectory));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpeningStartupHasNoImplicitScenarioAndExplicitSelectionHasNoYearConvention(bool exported)
    {
        var opening = ClientOptions.Parse([], Environment.CurrentDirectory, exported);
        Assert.Equal(!exported, opening.SkipStartupPresentation);
        Assert.Equal(exported, opening.ShowStartupNotices);
        Assert.Null(opening.PackageRoot);
        Assert.Null(opening.ScenarioId);
        Assert.Null(opening.PlayerForceId);
        var selected = ClientOptions.Parse(["--scenario", "custom-world", "--player-force", "73"], Environment.CurrentDirectory, exported);
        Assert.Equal("custom-world", selected.ScenarioId);
        Assert.Equal(!exported, selected.SkipStartupPresentation);
        Assert.Equal(exported, selected.ShowStartupNotices);
        Assert.Equal(exported, ClientOptions.Parse(["--content-package", "package", "--map-quit"], Environment.CurrentDirectory, exported).ShowStartupNotices);
        Assert.Equal(73, selected.PlayerForceId);
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--scenario", "custom", "--content-package", "package"], Environment.CurrentDirectory));
    }

    [Fact]
    public void IndependentUserDataIsAnExplicitStartupInput()
    {
        var root = Path.Combine(Environment.CurrentDirectory, "preview-userdata");
        var options = ClientOptions.Parse(["--user-data-root", root], Environment.CurrentDirectory);
        Assert.Equal(Path.GetFullPath(root), options.UserDataRoot);
        Assert.Null(ClientOptions.Parse([], Environment.CurrentDirectory).UserDataRoot);
    }

    [Fact]
    public void OfficerEditorStartsIndependentlyWithoutAnImplicitWorld()
    {
        var options = ClientOptions.Parse(["--officer-editor"], Environment.CurrentDirectory);
        Assert.True(options.OfficerEditor);
        Assert.False(options.ShowStartupNotices);
        Assert.Null(options.ScenarioId);
        Assert.Null(options.PackageRoot);
        Assert.False(options.RequiresWorldVerification);
    }

    [Theory]
    [InlineData("--scenario", "19")]
    [InlineData("--content-package", "package")]
    [InlineData("--text-smoke")]
    [InlineData("--map-smoke")]
    public void OfficerEditorRejectsSimultaneousWorldOrVerificationStartup(params string[] arguments)
    {
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--officer-editor", .. arguments], Environment.CurrentDirectory));
    }

    [Fact]
    public void MapCenterIsResolvedAgainstLoadedDimensionsInsteadOfTheOriginalMap()
    {
        var expanded = ClientOptions.Parse(["--map-center", "254,281"], Environment.CurrentDirectory);
        Assert.Equal(new(254, 281), expanded.ResolveMapCenter(300, 300));
        Assert.Equal(new(254, 281), expanded.ResolveMapCenter(300, 300, new(7, 9)));
        Assert.Throws<ArgumentException>(() => expanded.ResolveMapCenter(200, 200));
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--map-center", "-1,281"], Environment.CurrentDirectory));
        var normal = ClientOptions.Parse([], Environment.CurrentDirectory);
        Assert.Equal(new(0, 0), normal.ResolveMapCenter(1, 1));
        Assert.Equal(new(20, 15), normal.ResolveMapCenter(40, 30));
        Assert.Equal(new(7, 9), normal.ResolveMapCenter(40, 30, new(7, 9)));
    }

    [Fact]
    public void NormalStartupDoesNotEnableHistoricalVerification()
    {
        var options = ClientOptions.Parse([], Environment.CurrentDirectory);
        Assert.False(options.RequiresWorldVerification);
        Assert.False(options.TextSmoke);
    }

    [Fact]
    public void InterfaceVerificationDoesNotImplicitlyRunMapChecks()
    {
        var ui = ClientOptions.Parse(["--ui-smoke", "--map-quit"], Environment.CurrentDirectory);
        Assert.True(ui.RequiresWorldVerification);
        Assert.False(ui.ShowStartupNotices);
        Assert.True(ui.UiSmoke);
        Assert.False(ui.MapSmoke);
        var combined = ClientOptions.Parse(["--ui-smoke", "--map-smoke"], Environment.CurrentDirectory);
        Assert.True(combined.UiSmoke && combined.MapSmoke);
        Assert.False(combined.ShowStartupNotices);
        Assert.False(ClientOptions.Parse(["--text-smoke"], Environment.CurrentDirectory).ShowStartupNotices);
    }

    [Theory]
    [InlineData("--map-smoke")]
    [InlineData("--ui-smoke")]
    [InlineData("--runtime-smoke")]
    [InlineData("--information-smoke")]
    public void TextVerificationCannotSilentlySuppressWorldChecks(string worldCheck)
    {
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--text-smoke", worldCheck], Environment.CurrentDirectory));
    }

    [Fact]
    public void ComputerDamageBonusIsAnExplicitNewGameOption()
    {
        Assert.Equal(0, ClientOptions.Parse([], Environment.CurrentDirectory).ComputerDamageBonusPercent);
        Assert.Equal(100, ClientOptions.Parse(["--computer-damage-bonus", "100"], Environment.CurrentDirectory).ComputerDamageBonusPercent);
        Assert.Throws<ArgumentOutOfRangeException>(() => ClientOptions.Parse(["--computer-damage-bonus", "-1"], Environment.CurrentDirectory));
        Assert.Throws<ArgumentException>(() => ClientOptions.Parse(["--computer-damage-bonus"], Environment.CurrentDirectory));
    }
}
