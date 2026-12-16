using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Content.Tests;

public sealed class ScenarioIdentityTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void RemovedPersistentConditionsCannotEnterInitialWorldContent(int conditionId)
    {
        var scenario = Fixture() with { Units = [new(1, 9000, new(2, 2), 100)] };
        scenario.Validate();
        var options = San9.Content.Packages.ScenarioContentFiles.DataJsonOptions;
        var json = System.Text.Json.JsonSerializer.SerializeToNode(scenario, options)!;
        json["units"]![0]!["condition"] = conditionId;
        var invalid = System.Text.Json.JsonSerializer.Deserialize<ScenarioInitialState>(json.ToJsonString(), options)!;
        Assert.Throws<InvalidDataException>(() => invalid.Validate());
    }

    [Fact]
    public void OldMemberOrderContentRequiresReconversion()
    {
        var options = San9.Content.Packages.ScenarioContentFiles.DataJsonOptions;
        var scenario = Fixture() with { Units = [new(1, 9000, new(2, 2), 100)] };
        var json = System.Text.Json.JsonSerializer.SerializeToNode(scenario, options)!;
        var unit = json["units"]![0]!.AsObject();
        Assert.False(unit.ContainsKey("memberOrder"));
        unit["memberOrder"] = System.Text.Json.JsonSerializer.SerializeToNode(new[] { 10 });
        json["schemaVersion"] = ScenarioInitialState.CurrentSchemaVersion - 1;
        var previous = System.Text.Json.JsonSerializer.Deserialize<ScenarioInitialState>(json.ToJsonString(), options)!;
        Assert.Throws<InvalidDataException>(() => previous.Validate());
    }

    private static ScenarioInitialState Fixture() => new(ScenarioInitialState.CurrentSchemaVersion, "expanded", 190, 1, 1, 9000,
        [new(9000, "force", 0, 0)],
        Enumerable.Range(0, 75).Select(i => new SettlementInitialState(1000 + i, $"city.{i}", 9000,
            i, 0, 0, 100, 100, 0, []) { Kind = SettlementKind.City, MerchantPresenceChance = 100 }).ToArray(),
        new() { [2000] = "region" }, new() { [2000] = 1074 }) { Information = new([], [], [], [new San9.Core.Domain.CorpsState(9000, 9000, null, new(100, 100)) { IsRoot = true }], []) };

    [Fact]
    public void CityIdentityAndCountAreIndependentOfOriginalSlots()
    {
        Fixture().Validate();
    }

    [Fact]
    public void GeographyPublishesOnlyOrdinaryCityLinks()
    {
        var scenario = Fixture() with { CityConnections = [new(1000, 1074)] };
        var options = San9.Content.Packages.ScenarioContentFiles.DataJsonOptions;
        var json = System.Text.Json.JsonSerializer.SerializeToElement(ScenarioGeography.From(scenario), options);
        Assert.False(json.TryGetProperty("militaryCityConnections", out _));
        Assert.Equal(1074, Assert.Single(json.GetProperty("cityConnections").EnumerateArray()).GetProperty("toCityId").GetInt32());
        Assert.False(System.Text.Json.JsonSerializer.SerializeToElement(scenario, options).TryGetProperty("militaryCityConnections", out _));
    }

    [Fact]
    public void RegionMustReferenceAnExistingCityRatherThanANameEntry()
    {
        var scenario = Fixture();
        Assert.Throws<InvalidDataException>(() => (scenario with { RegionCityIds = new() { [2000] = 2000 } }).Validate());
        var settlements = scenario.Settlements.ToArray();
        settlements[^1] = settlements[^1] with { Kind = SettlementKind.Facility, Icons = [] };
        Assert.Throws<InvalidDataException>(() => (scenario with { Settlements = settlements }).Validate());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public void FacilityCannotAcquireCityIconsThroughItsId(int id)
    {
        var scenario = Fixture();
        var settlements = scenario.Settlements.ToArray();
        settlements[0] = settlements[0] with { Id = id, Kind = SettlementKind.Facility };
        Assert.Throws<InvalidDataException>(() => (scenario with { Settlements = settlements }).Validate());
    }
}
