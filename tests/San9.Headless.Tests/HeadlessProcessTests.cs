using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Tests;

namespace San9.Headless.Tests;

public sealed class HeadlessProcessTests : HeadlessTestDirectory
{
    [Fact]
    public async Task EntryPointRunsAllModesAcrossProcessesAndEmitsRuleWarnings()
    {
        var verified = await Run("verify", "--fixture", "--xuns", "1", "--output", _directory);
        Assert.Equal(0, verified.Code);
        Assert.True(verified.Report.GetProperty("success").GetBoolean());
        Assert.Equal(1, verified.Report.GetProperty("completedXun").GetInt32());
        string[] lines = File.ReadAllLines(FilePath("commands.jsonl"), Encoding.UTF8);
        var header = JsonNode.Parse(lines[0])!;
        header["rulesVersion"] = "older-process-test-rules";
        lines[0] = header.ToJsonString();
        File.WriteAllLines(FilePath("commands.jsonl"), lines, new UTF8Encoding(false));
        var run = await Run("run", "--fixture", "--log", FilePath("commands.jsonl"), "--restore", FilePath("initial.save.json"),
            "--save", FilePath("run.save.json"), "--report", FilePath("run-report.json"));
        Assert.Equal(0, run.Code);
        Assert.Single(run.Report.GetProperty("rulesVersionWarnings").EnumerateArray());
        StateAssert.Equal(ReadSession("continuous.save.json"), ReadSession("run.save.json"));
        using var report = JsonDocument.Parse(File.ReadAllBytes(FilePath("run-report.json")));
        Assert.True(JsonElement.DeepEquals(run.Report, report.RootElement));
    }

    [Fact]
    public async Task InvalidModeReturnsUsageExitCodeAndMachineReadableOutput()
    {
        var result = await Run("unsupported");
        Assert.Equal(2, result.Code);
        Assert.Equal("usage", result.Report.GetProperty("firstFailure").GetProperty("code").GetString());
    }

    private static async Task<(int Code, JsonElement Report)> Run(params string[] args)
    {
        var result = await RunProcess(args);
        string expectedErrors = string.Concat(result.Report.GetProperty("rulesVersionWarnings")
            .EnumerateArray().Select(w => w.GetProperty("message").GetString() + Environment.NewLine));
        Assert.Equal(expectedErrors, result.Errors);
        return (result.Code, result.Report);
    }
}
