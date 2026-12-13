using System.Text.Json.Nodes;
using San9.Application.Diagnostics;
using San9.Application.Persistence;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class ModEnvironmentTests
{
    private static readonly ModIdentity Data = new("demo.data", "1", "first");
    private static readonly ModIdentity Logic = new("demo.logic", "2", "second");

    [Fact]
    public async Task NewGameFreezesOrderedInputForCheckpointsSavesAndScripts()
    {
        var scenario = G01ScenarioTests.Fixture();
        var input = new[] { Logic, Data };
        using var outer = ModEnvironment.Use(input);
        input[0] = Data;
        var session = await Task.Run(() => GameSession.Start(scenario, 123, enableXunStartCheckpoints: true));
        Assert.Equal([Logic, Data], session.Mods);
        Assert.Equal(session.Mods, session.TakeXunStartCheckpoint()!.Mods);
        byte[] bytes;
        using (ModEnvironment.Use([]))
        {
            var vanilla = GameSession.Start(scenario, 123);
            Assert.False(JsonNode.Parse(SaveService.Encode(vanilla))!["session"]!.AsObject().ContainsKey("mods"));
            Assert.False(JsonNode.Parse(CanonicalJson.Encode(CommandLogService.CreateHeader(vanilla)))!.AsObject().ContainsKey("mods"));
            Assert.Equal("$.mods", SessionDiagnostics.Compare(session, vanilla)!.Path);
            Assert.Equal(session.Mods, CommandLogService.CreateHeader(session).Mods);
            bytes = SaveService.Encode(session);
            Assert.Equal(SaveFailure.MissingContent, Assert.Throws<SaveException>(() => SaveService.Load(bytes, scenario)).Failure);
        }
        Assert.True(SessionDiagnostics.AreEqual(session.Capture(), SaveService.Decode(bytes, scenario).Capture()));
        Assert.Equal(session.Mods, SaveService.Load(bytes, scenario).Mods);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("order")]
    [InlineData("version")]
    [InlineData("fingerprint")]
    public void WrongEnvironmentRejectsRestoreAndFirstLogLineBeforeApplyingAnything(string reason)
    {
        var scenario = G01ScenarioTests.Fixture();
        var path = Path.GetTempFileName();
        try
        {
            GameSession original;
            using (ModEnvironment.Use([Data, Logic]))
            {
                original = GameSession.Start(scenario, 123);
                CommandLogService.Write(path, CommandLogService.CreateHeader(original),
                    [original.Request(new ChronicleOperation("未执行"))]);
            }
            ModIdentity[] alternate = reason switch
            {
                "missing" => [Data],
                "extra" => [Data, new("demo.extra", "1", "third"), Logic],
                "order" => [Logic, Data],
                "version" => [Data, Logic with { Version = "3" }],
                _ => [Data, Logic with { Fingerprint = "changed" }]
            };
            using var scope = ModEnvironment.Use(alternate);
            var other = GameSession.Start(scenario, 123, enableXunStartCheckpoints: true);
            Assert.NotNull(other.TakeXunStartCheckpoint());
            other.RetryXunStartCheckpoint(original.Capture());
            Assert.Null(other.TakeXunStartCheckpoint());
            Assert.Throws<ArgumentException>(() => GameSession.Restore(scenario, original.Capture()));
            var error = Assert.Throws<SaveException>(() => SaveService.Decode(SaveService.Encode(original), scenario));
            Assert.Equal(SaveFailure.MissingContent, error.Failure);
            Assert.Contains(reason switch
            {
                "missing" => "缺少模组",
                "extra" => "demo.extra",
                "order" => "顺序",
                "version" => "版本",
                _ => "指纹"
            }, error.Message);
            Assert.Equal(1, Assert.Throws<CommandLogException>(() => CommandLogService.ReadHeader(path)).Line);
            Assert.Equal(1, Assert.Throws<CommandLogException>(() => CommandLogService.Replay(path, other)).Line);
            Assert.Empty(other.Chronicle);
            Assert.Equal(0, other.NextOperationSequence);
            Assert.Equal(1, CommandLogService.Replay(path, original).Accepted);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ParallelHostsAreIndependentAndInputsMustBeCompleteAndUnique()
    {
        Assert.Throws<ArgumentException>(() => ModEnvironment.Use([Data, Data]));
        Assert.Throws<ArgumentException>(() => ModEnvironment.Use([Data with { Fingerprint = "" }]));
        var scenario = G01ScenarioTests.Fixture();
        var vanilla = SaveService.Encode(GameSession.Start(scenario, 123));
        await Task.WhenAll(new[] { Data, Logic }.Select(async mod =>
        {
            using var scope = ModEnvironment.Use([mod]);
            await Task.Yield();
            Assert.Equal(mod, Assert.Single(GameSession.Start(scenario, 123).Mods));
            Assert.Equal(SaveFailure.MissingContent, Assert.Throws<SaveException>(() => SaveService.Decode(vanilla, scenario)).Failure);
        }));
        Assert.Empty(ModEnvironment.Current);
    }
}
