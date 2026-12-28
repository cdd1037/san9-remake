using System.Text.Json.Nodes;
using San9.Content.Mods;

namespace San9.Content.Tests;

public sealed class ModPatchesTests
{
    private static JsonNode Json(string source) => JsonNode.Parse(source)!;
    private static JsonArray Ops(string source) => Json(source).AsArray();

    [Fact]
    public void MergePreservesOtherFieldsAndReportsThePreviousFieldOwner()
    {
        var original = Json("""{"officers":[{"id":7,"war":76,"name":"甲","details":{"rank":1,"active":true}}]}""");
        var engine = new ModPatches();
        var changed = engine.Apply("alpha", "actors.json", original, Ops("""
            [{"op":"patch","path":"/officers/@7","value":{"war":92,"details":{"rank":2}}}]
            """));
        var next = engine.Apply("beta", "actors.json", changed, Ops("""
            [{"op":"patch","path":"/officers/@7","value":{"name":"乙","details":{"active":false}}}]
            """));
        Assert.Empty(engine.Conflicts);
        var final = engine.Apply("gamma", "actors.json", next, Ops("""
            [{"op":"replace","path":"/officers/@7/details/rank","value":3}]
            """));
        Assert.True(JsonNode.DeepEquals(final, Json("""{"officers":[{"id":7,"war":92,"name":"乙","details":{"rank":3,"active":false}}]}""")));
        Assert.Equal(76, original["officers"]![0]!["war"]!.GetValue<int>());
        string conflict = Assert.Single(engine.Conflicts);
        Assert.Contains("actors.json/officers/@7/details/rank", conflict);
        Assert.Contains("gamma", conflict);
        Assert.Contains("alpha", conflict);
        var replaced = engine.Apply("delta", "actors.json", final, Ops("""
            [{"op":"replace","path":"/officers/@7","value":{"id":7,"war":1}}]
            """));
        Assert.Equal(4, engine.Conflicts.Count);
        engine.Apply("epsilon", "actors.json", replaced, Ops("""
            [{"op":"patch","path":"/officers/@7","value":{"war":2}}]
            """));
        Assert.Contains("delta", engine.Conflicts.Last());
    }

    [Fact]
    public void BatchIndexesFollowStructureChangesAndProtectFormationIdentities()
    {
        var original = Json("""
            {"navalTraining":[{"formationId":5,"learnedTacticIds":[99]},{"formationId":6,"learnedTacticIds":[1]}],
             "formationGrants":[{"formationId":3,"condition":1}]}
            """);
        var changes = Ops("""
            [{"op":"remove","path":"/navalTraining/@5"},
             {"op":"append","path":"/navalTraining/@6/learnedTacticIds","value":[2]},
             {"op":"add","path":"/navalTraining","value":{"formationId":7,"learnedTacticIds":[3]}},
             {"op":"reorder","path":"/navalTraining","value":[7,6]},
             {"op":"subtract","path":"/navalTraining/@6/learnedTacticIds","value":1},
             {"op":"append","path":"/navalTraining","value":{"formationId":4,"learnedTacticIds":[4]}},
             {"op":"subtract","path":"/navalTraining","value":{"formationId":7,"learnedTacticIds":[3]}},
             {"op":"patch","path":"/navalTraining/@4","value":{"learnedTacticIds":[8]}},
             {"op":"replace","path":"/formationGrants/@3/condition","value":2}]
            """);
        var result = new ModPatches().Apply("a", "file", original, changes);
        Assert.True(JsonNode.DeepEquals(result, Json("""
            {"navalTraining":[{"formationId":6,"learnedTacticIds":[2]},{"formationId":4,"learnedTacticIds":[8]}],
             "formationGrants":[{"formationId":3,"condition":2}]}
            """)));
        Assert.True(JsonNode.DeepEquals(result, new ModPatches().Apply("b", "file", original, ModPatches.Diff(original, result))));
        foreach (string operation in new[]
        {
            """{"op":"remove","path":"/navalTraining/@5/formationId"}""",
            """{"op":"patch","path":"/formationGrants/@3","value":{"formationId":42}}""",
            """{"op":"replace","path":"/formationGrants/0","value":{"formationId":42}}""",
            """{"op":"add","path":"/navalTraining","value":{"formationId":5}}"""
        })
            Assert.Throws<InvalidDataException>(() => new ModPatches().Apply("a", "file", original, new JsonArray(Json(operation))));
    }

    [Fact]
    public void LargeCatalogEditsFollowIdsWhenTheBaselineIsReordered()
    {
        var rows = new JsonArray();
        for (int id = 0; id < 1000; id++) rows.Add(new JsonObject { ["id"] = id, ["name"] = $"person{id}", ["war"] = 20 });
        var original = new JsonObject { ["officers"] = rows };
        var edited = original.DeepClone();
        foreach (var row in edited["officers"]!.AsArray()) row!["war"] = row["id"]!.GetValue<int>() % 101;
        var operations = ModPatches.Diff(original, edited);
        var reversed = new JsonObject { ["officers"] = new JsonArray(rows.Reverse().Select(o => o!.DeepClone()).ToArray()) };
        var result = new ModPatches().Apply("player", "officers", reversed, operations);
        foreach (var row in result["officers"]!.AsArray()) Assert.Equal(row!["id"]!.GetValue<int>() % 101, row["war"]!.GetValue<int>());
        Assert.Equal(999, result["officers"]![0]!["id"]!.GetValue<int>());
    }

    [Fact]
    public void SymbolicIdsResolveInSelectorsAndReferencesAndCountersNeverRecede()
    {
        var engine = new ModPatches();
        var officers = engine.Apply("demo", "officers.json", Json("""{"officers":[],"nextOfficerId":8}"""), Ops("""
            [{"op":"add","path":"/officers","value":{"id":{"$id":"demo:officer.alpha"},"war":36}},
             {"op":"patch","path":"/officers/@demo:officer.alpha","value":{"war":51}}]
            """));
        int id = ModPatches.StableId("demo:officer.alpha");
        Assert.Equal(1938654686, id);
        Assert.Equal(id, officers["officers"]![0]!["id"]!.GetValue<int>());
        Assert.Equal(51, officers["officers"]![0]!["war"]!.GetValue<int>());
        Assert.Equal(8L, officers["nextOfficerId"]!.GetValue<long>());
        var scenario = engine.Apply("second", "scenario.json", Json("{}"), Ops("""
            [{"op":"patch","path":"","value":{"leaderId":{"$id":"demo:officer.alpha"}}}]
            """));
        Assert.Equal(id, scenario["leaderId"]!.GetValue<int>());
        var removed = engine.Apply("third", "officers.json", officers, Ops("""
            [{"op":"remove","path":"/officers/@demo:officer.alpha"},
             {"op":"replace","path":"/nextOfficerId","value":0}]
            """));
        Assert.Empty(removed["officers"]!.AsArray());
        Assert.Equal(8L, removed["nextOfficerId"]!.GetValue<long>());
    }

    [Fact]
    public void RejectsSymbolCollisionsAndDoesNotPublishClaimsOnFailure()
    {
        var engine = new ModPatches();
        var baseline = Json("""{"items":[]}""");
        var first = Ops("""[{"op":"add","path":"/items","value":{"id":{"$id":"demo:new.64821"}}}]""");
        var second = Ops("""[{"op":"add","path":"/items","value":{"id":{"$id":"demo:new.40209"}}}]""");
        var collision = new JsonArray(first[0]!.DeepClone(), second[0]!.DeepClone());
        var error = Assert.Throws<InvalidDataException>(() => engine.Apply("one", "test.json", baseline, collision));
        Assert.Contains("模组标识冲突", error.Message);
        var failed = new JsonArray(first[0]!.DeepClone(), Json("""{"op":"remove","path":"/missing"}"""));
        Assert.Throws<InvalidDataException>(() => engine.Apply("one", "test.json", baseline, failed));
        engine.Apply("two", "test.json", baseline, second);
        Assert.Empty(engine.Conflicts);
        Assert.Throws<InvalidDataException>(() => engine.Apply("three", "other.json", baseline, first));
        Assert.True(JsonNode.DeepEquals(baseline, Json("""{"items":[]}""")));
    }

    [Theory]
    [InlineData("""{"op":"add","path":"/rows","value":{"id":1}}""")]
    [InlineData("""{"op":"patch","path":"/rows/@1","value":{"id":3}}""")]
    [InlineData("""{"op":"replace","path":"/rows/@1","value":{"id":5}}""")]
    [InlineData("""{"op":"replace","path":"/rows/@1/id","value":null}""")]
    [InlineData("""{"op":"remove","path":"/rows/@1/id"}""")]
    [InlineData("""{"op":"remove","path":"/rows/@=1"}""")]
    [InlineData("""{"op":"merge","path":"","value":{}}""")]
    [InlineData("""{"op":"add","path":"/absent/key","value":true}""")]
    [InlineData("""{"op":"patch","path":"","value":{},"excess":1}""")]
    [InlineData("""{"op":"append","path":"/rows","value":{"id":{"$id":"bad"}}}""")]
    [InlineData("""{"op":"replace","path":"/rows/9","value":true}""")]
    [InlineData("""{"op":"patch","path":"/rows/@1"}""")]
    [InlineData("""{"op":"patch","path":"/bad~x","value":{}}""")]
    public void InvalidTargetsAndMalformedOperationsReportContext(string source)
    {
        var error = Assert.Throws<InvalidDataException>(() => new ModPatches().Apply("sample", "a.json",
            Json("""{"rows":[{"id":1}]}"""), new JsonArray(Json(source))));
        Assert.Contains("sample", error.Message);
        Assert.Contains("a.json", error.Message);
        Assert.Contains("1", error.Message);
    }

    [Fact]
    public void ExportRoundTripsRowsWithTypedIdsNullsPartialSetsEscapingAndOrdering()
    {
        var before = Json("""
            {"rows":[{"id":"1","x":9},{"id":1,"x":3},{"id":"x/y~z","a/b":null}],"providedTactics":[1,2,3],
             "cells":[{"x":0},{"x":1}],"unknown":4,"old":0}
            """);
        var after = Json("""
            {"rows":[{"id":"x/y~z","a/b":false},{"id":1,"x":null},{"id":3}],"providedTactics":[4,2],
             "cells":[{"x":0},{"x":2}],"unknown":4,"new":null}
            """);
        var diff = ModPatches.Diff(before, after);
        Assert.Empty(ModPatches.Diff(before, before));
        Assert.Contains("/rows/@=x~1y~0z", diff.ToJsonString());
        Assert.Contains("/rows/@=1", diff.ToJsonString());
        Assert.Contains("/rows/@1", diff.ToJsonString());
        Assert.DoesNotContain("unknown", diff.ToJsonString());
        var engine = new ModPatches();
        Assert.True(JsonNode.DeepEquals(after, engine.Apply("demo", "data.json", before, diff)));
        var extended = new ModPatches().Apply("extra", "data.json", before, Ops("""
            [{"op":"append","path":"/providedTactics","value":81},{"op":"add","path":"/rows","value":{"id":8}}]
            """));
        var merged = engine.Apply("demo", "data.json", extended, diff);
        Assert.True(JsonNode.DeepEquals(merged["providedTactics"], Json("[4,2,81]")));
        Assert.Equal(8, merged["rows"]![3]!["id"]!.GetValue<int>());
    }

    [Fact]
    public void ExportRemapsOnlyOwnedGalleryReferencesEvenWhenNoNumericIdsChange()
    {
        var after = new Dictionary<string, JsonNode>
        {
            ["scenario"] = Json("""
                {"scenarioId":"test","information":{
                    "treasures":[{"imageKey":"user/owl","name":"user/owl"},{"imageKey":"library/one"}],
                    "formations":[{"presentation":{"patternKey":"mod/base/owl"}},{"presentation":{"patternKey":"user/owl"}}]}}
                """)
        };
        var keys = new Dictionary<string, string> { ["user/owl"] = "mod/addon/owl" };
        var result = ModPatches.NamespaceNewIds("addon", new Dictionary<string, JsonNode>(), after, keys);
        var info = result["scenario"]["information"]!;
        Assert.Equal("mod/addon/owl", info["treasures"]![0]!["imageKey"]!.GetValue<string>());
        Assert.Equal("user/owl", info["treasures"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("library/one", info["treasures"]![1]!["imageKey"]!.GetValue<string>());
        Assert.Equal("mod/base/owl", info["formations"]![0]!["presentation"]!["patternKey"]!.GetValue<string>());
        Assert.Equal("mod/addon/owl", info["formations"]![1]!["presentation"]!["patternKey"]!.GetValue<string>());
    }

    [Fact]
    public void EditorExportRemapsSharedCatalogIdentitiesAndScenarioReferencesTogether()
    {
        var before = new Dictionary<string, JsonNode>
        {
            ["people"] = Json("""{"nextOfficerId":7,"officers":[{"id":6}]}"""),
            ["rules"] = Json("""
                {"nextFormationId":7,"nextTacticId":7,"nextTreasureId":7,"nextOfficeId":7,"nextRankId":7,
                 "information":{"tactics":[],"formations":[],"treasures":[],"ranks":[],"offices":[]},
                 "military":{"tactics":[],"formations":[]}}
                """)
        };
        var after = new Dictionary<string, JsonNode>
        {
            ["people"] = Json("""
                {"nextOfficerId":8,"officers":[{"id":6},{"id":7,"nameKey":"authored.officer.7","bloodlineId":7,
                "leadership":7,"learnedTactics":[7]}]}
                """),
            ["rules"] = Json("""
                {"nextFormationId":8,"nextTacticId":8,"nextTreasureId":8,"nextOfficeId":8,"nextRankId":8,
                 "information":{"tactics":[{"id":7}],"formations":[{"id":7}],"treasures":[{"id":7,"tacticId":7,"favoredOwnerIds":[7]}],
                 "ranks":[{"id":7}],"offices":[{"id":7,"requiredRankId":7}]},
                 "military":{"tactics":[{"id":7,"compatibleFormations":[7]}],"formations":[{"id":7,"requiredTacticId":7}]}}
                """),
            ["scenario"] = Json("""
                {"scenarioId":"family","forces":[{"id":7,"rankId":7,"providedTactics":[7],"leaderId":7,"formationGrants":[{"formationId":7}]}],
                 "officers":[{"id":7,"officeId":7,"overrides":{"parentId":{"value":7},"learnedTactics":{"value":[7]}}}],
                 "units":[{"commanderId":7,"memberPositions":{"7":{"column":7}}}],
                 "information":{"treasureStates":[{"id":7,"placement":{"officerId":7}}],"relations":[{"firstId":7}]}}
                """)
        };
        var result = ModPatches.NamespaceNewIds("a", before, after);
        int Id(string kind) => ModPatches.StableId($"a:{kind}.7");
        var person = result["people"]["officers"]![1]!;
        Assert.Equal(Id("officer"), person["id"]!.GetValue<int>());
        Assert.Equal($"authored.officer.{Id("officer")}", person["nameKey"]!.GetValue<string>());
        Assert.Equal(Id("officer"), person["bloodlineId"]!.GetValue<int>());
        Assert.Equal(7, person["leadership"]!.GetValue<int>());
        Assert.Equal(Id("tactic"), person["learnedTactics"]![0]!.GetValue<int>());
        var force = result["scenario"]["forces"]![0]!;
        Assert.Equal(7, force["id"]!.GetValue<int>());
        Assert.Equal(Id("rank"), force["rankId"]!.GetValue<int>());
        Assert.Equal(Id("officer"), force["leaderId"]!.GetValue<int>());
        Assert.Equal(Id("formation"), force["formationGrants"]![0]!["formationId"]!.GetValue<int>());
        var officer = result["scenario"]["officers"]![0]!;
        Assert.Equal(Id("office"), officer["officeId"]!.GetValue<int>());
        Assert.Equal(Id("officer"), officer["overrides"]!["parentId"]!["value"]!.GetValue<int>());
        Assert.Equal(Id("tactic"), officer["overrides"]!["learnedTactics"]!["value"]![0]!.GetValue<int>());
        var unit = result["scenario"]["units"]![0]!;
        Assert.Equal(Id("officer"), unit["commanderId"]!.GetValue<int>());
        Assert.Equal(7, unit["memberPositions"]![Id("officer").ToString()]!["column"]!.GetValue<int>());
        var info = result["scenario"]["information"]!;
        Assert.Equal(7, info["relations"]![0]!["firstId"]!.GetValue<int>());
        Assert.Equal(Id("treasure"), info["treasureStates"]![0]!["id"]!.GetValue<int>());
        Assert.Equal(Id("officer"), info["treasureStates"]![0]!["placement"]!["officerId"]!.GetValue<int>());
        Assert.Equal(Id("tactic"), result["rules"]["military"]!["formations"]![0]!["requiredTacticId"]!.GetValue<int>());
        Assert.Equal(Id("formation"), result["rules"]["military"]!["tactics"]![0]!["compatibleFormations"]![0]!.GetValue<int>());
        Assert.Equal(7, after["people"]["officers"]![1]!["id"]!.GetValue<int>());
        var second = ModPatches.NamespaceNewIds("b", before, after);
        foreach (string file in before.Keys)
        {
            var engine = new ModPatches();
            var first = engine.Apply("a", file, before[file], ModPatches.Diff(before[file], result[file]));
            Assert.True(JsonNode.DeepEquals(result[file], first));
            var both = engine.Apply("b", file, first, ModPatches.Diff(before[file], second[file]));
            Assert.Empty(engine.Conflicts);
            if (file == "people")
            {
                Assert.Equal(3, both["officers"]!.AsArray().Count);
                Assert.Equal(7L, both["nextOfficerId"]!.GetValue<long>());
            }
        }
    }
}
