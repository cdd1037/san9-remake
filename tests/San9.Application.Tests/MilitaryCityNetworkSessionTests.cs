using System.Text.Json;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;
using Xunit.Abstractions;

namespace San9.Application.Tests;

/// <summary>Uses the public fixture by default; an explicitly supplied converted map can be compared with an expected graph.</summary>
public sealed class MilitaryCityNetworkConvertedMapTests(ITestOutputHelper output)
{
    [Fact]
    public void SessionLoadsConvertedMilitaryLinksWithoutGeneratingThem()
    {
        string? path = Environment.GetEnvironmentVariable("SAN9_MILITARY_NEIGHBOR_SCENARIO");
        var content = string.IsNullOrWhiteSpace(path) ? G01ScenarioTests.Fixture() :
            JsonSerializer.Deserialize<ScenarioInitialState>(File.ReadAllText(path), ScenarioContentFiles.DataJsonOptions)!;
        var session = GameSession.Start(content, 190);
        var network = session.View.Rules.MilitaryCities;
        output.WriteLine($"ImportedDirectedLinks={network.Connections.Length}");
        Assert.Equal(content.MilitaryCityConnections.ToArray(), network.Connections.ToArray());
        Assert.Equal(new MilitaryCityNetworkDiagnostics(0, 0, 0, 0), network.Diagnostics);
        string? reference = Environment.GetEnvironmentVariable("SAN9_MILITARY_NEIGHBOR_REFERENCE");
        if (!string.IsNullOrWhiteSpace(reference))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(reference));
            var expected = document.RootElement.GetProperty("graph").EnumerateArray()
                .Select(pair => new CityConnection(pair[0].GetInt32(), pair[1].GetInt32())).ToArray();
            Assert.Equal(expected, network.Connections.ToArray());
        }
    }
}
