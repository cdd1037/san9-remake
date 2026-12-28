using System.Reflection;
using System.Runtime.Loader;
using San9.Application;
using San9.Application.Presentation;
using San9.Content.Mods;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Mod.Hosting;

namespace San9.Headless.Tests;

public sealed class LogicModTests
{
    // Godot exports resolve both the game and 0Harmony in an isolated component context.
    private sealed class GameContext() : AssemblyLoadContext("San9.ModTests")
    {
        protected override Assembly? Load(AssemblyName name) => name.Name == "0Harmony" || name.Name!.StartsWith("San9.", StringComparison.Ordinal)
            ? LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, name.Name + ".dll")) : null;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchingBuildCannotOverrideIncompatibleHostApi(bool useHarmony)
    {
        var manifest = new ModManifest("sample.commander", "Commander", "1")
        {
            Assembly = "CommanderBonus.dll", UseHarmony = useHarmony,
            HostApiVersion = LogicModHost.HostApiVersion + 1, SupportedGameBuilds = [LogicModHost.GameBuild]
        };
        var error = Assert.Throws<InvalidDataException>(() =>
            LogicModHost.Validate([new(AppContext.BaseDirectory, manifest)]));
        Assert.Contains("宿主接口", error.Message);
    }

    [Fact]
    public void NativeRulesAffectDeploymentAndRecruitmentAndExplicitHarmonyPatchesGameCode()
    {
        var isolated = new GameContext().LoadFromAssemblyPath(typeof(LogicModTests).Assembly.Location);
        var method = isolated.GetType(typeof(LogicModTests).FullName!)!.GetMethod(nameof(ExercisePlugins),
            BindingFlags.Static | BindingFlags.NonPublic)!;
        method.CreateDelegate<Action>()();
        Assert.Equal(10000u, CommanderCapacity.Read(false, null, null));
        Assert.Equal(2100, DomesticDevelopment.RecruitCount(10000, 0, 10000, 1000, [new(70, 70, 70, 70)]));
        Assert.Equal(5, PersonnelRewardMath.Gain(20, 10));
    }

    private static void ExercisePlugins()
    {
        var native = new ModManifest("sample.commander", "Commander", "1")
            { Assembly = "CommanderBonus.dll" };
        var recruits = new ModManifest("sample.recruit", "Recruit", "1")
            { Assembly = "RecruitBonus.dll", SupportedGameBuilds = ["san9-core-g10-v280-mod1"] };
        var patch = new ModManifest("sample.reward", "Reward", "1")
            { Assembly = "RewardBonus.dll", SupportedGameBuilds = [LogicModHost.GameBuild], UseHarmony = true };
        var root = AppContext.BaseDirectory;
        InstalledMod[] plugins = [new(root, native), new(root, recruits), new(root, patch)];
        LogicModHost.Validate(plugins);
        Assert.Throws<InvalidDataException>(() => LogicModHost.Initialize(plugins,
            _ => Assert.Fail("Code ran before final trust verification"), () => throw new InvalidDataException("changed")));
        Assert.Equal(10000u, CommanderCapacity.Read(false, null, null));
        LogicModHost.Initialize(plugins, _ => { });
        LogicModHost.Validate(plugins);
        Assert.Throws<InvalidOperationException>(() => LogicModHost.Initialize([], _ => { }));
        Assert.Throws<InvalidOperationException>(() => RuleModifiers.Freeze([], []));
        var gain = typeof(PersonnelRewardMath).GetMethod(nameof(PersonnelRewardMath.Gain))!;
        Assert.Equal(6, gain.Invoke(null, [20, 10]));
        Assert.Equal(1, gain.Invoke(null, [99, 10]));

        var definition = new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, "commander", 190, 1, 1, 1,
            [new(1, "force", 1, 100)],
            [new(1, "origin", 1, 0, 1, 30000, 100, 100, 70, []) { DraftPopulation = 10000, SoldierCapacity = 100000 },
             new(2, "destination", 1, 3, 1, 100, 100, 100, 30, [])], [], [])
        {
            Officers = [new("officer", new(1, 1, 1, new(70, 70, 70, 70), false))],
            Military = new(4, 3, [.. Enumerable.Repeat(0, 12)], [new(0, 2, null)],
                [new(100, 2, 50, 30000, 5, new(1, 1), TravelMode.Land)],
                [new(1, new(2, 7), new(1, 1)), new(2, new(17, 7), new(1, 1))]),
            Information = new([], [], [], [new CorpsState(1, 1, null, new(10000, 10000)) { IsRoot = true }], [])
        };
        var session = GameSession.Start(definition, 42);
        var draft = new DeploymentDraft(session.View, 1);
        Assert.True(draft.SetMembers([1]));
        Assert.Equal(12000u, draft.MaximumSoldiers);
        var deploy = new DeployUnitCommand(Guid.NewGuid(), 1, 0, 1, [1], draft.MaximumSoldiers, 100,
            new(MilitaryOrderKind.Move, new(12, 7), null));
        Assert.False(session.Execute(new("player"), deploy with { Soldiers = 12001 }).Submission.Accepted);
        var result = session.Execute(new("player"), deploy);
        Assert.True(result.Submission.Accepted, result.Submission.Rejection.ToString());
        Assert.Equal(draft.MaximumSoldiers, Assert.Single(session.Snapshot.Units).Soldiers);

        var economy = GameSession.Start(definition, 42);
        var recruit = new FacilityCommandDraft(economy, 1, "recruit");
        Assert.True(recruit.SetMembers([1]));
        Assert.Equal(2625, recruit.RecruitCount);
        Assert.Equal(263u, recruit.Cost);
        var order = Assert.IsType<DevelopCommand>(recruit.CreateCommand(Guid.NewGuid(), 0));
        var excessive = order with { Development = order.Development with { RecruitAmount = 2626 } };
        Assert.False(economy.Execute(new("player"), excessive).Submission.Accepted);
        var outcome = economy.Execute(new("player"), order);
        Assert.True(outcome.Submission.Accepted, outcome.Submission.Rejection.ToString());
        Assert.Equal(recruit.RecruitCount, Assert.Single(outcome.Events.OfType<DevelopmentCompletedEvent>()).Increment);
        Assert.Equal(recruit.Money - recruit.Cost, economy.View.PlayerCorps!.Treasury.Money);
        var city = economy.Snapshot.Settlements.Single(s => s.Id == 1);
        Assert.Equal(32625u, city.Soldiers);
        Assert.Equal(7375u, city.DraftPopulation);
        OfficerAbilities[] people = [new(70, 70, 70, 70)];
        Assert.Equal(2200, DomesticDevelopment.RecruitCount(2200, 0, 10000, 1000, people));
        Assert.Equal(2200, DomesticDevelopment.RecruitCount(10000, 7800, 10000, 1000, people));
        Assert.Equal(2200, DomesticDevelopment.RecruitCount(10000, 0, 10000, 220, people));
        Assert.Equal(0, DomesticDevelopment.RecruitCount(10000, 0, 10000, 1000, []));
    }
}
