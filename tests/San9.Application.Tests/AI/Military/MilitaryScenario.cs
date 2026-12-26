using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

internal static class MilitaryScenario
{
    internal static AiDefinition Without(this AiDefinition policy, params AiWork[] disabled) =>
        policy with { WorkRules = policy.WorkRules.ToImmutableDictionary(p => p.Key,
            p => disabled.Contains(p.Key) ? p.Value with { Enabled = false } : p.Value) };

    internal static UnitState Column(int id, int commander, int x, uint soldiers, MilitaryOrder order, int home = 1) =>
        new(id, 1, new(x, 7), soldiers)
        {
            FormationId = 400, CommanderId = commander, CorpsId = 1, ServicePlaceId = home, Morale = 80, Order = order,
            MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(commander, BattleRank.Middle))
        };

    internal static WorldSnapshot WithUnits(WorldSnapshot world, params UnitState[] units) => world with
    {
        Officers = world.Officers.Select(p => units.SingleOrDefault(u => u.CommanderId == p.Id) is { } unit
            ? p with { UnitId = unit.Id, SettlementId = null } : p).ToArray(),
        Units = units, Simulation = world.Simulation with { NextUnitId = units.Max(u => u.Id) + 1 }
    };

    internal static ScenarioInitialState WithRequester(ScenarioInitialState basis, int home = 3) => basis with
    {
        Forces = [.. basis.Forces, new(3, "requester", 3, 50) { LeaderId = 101 }],
        Settlements = [.. basis.Settlements, basis.Settlements[1] with { Id = home, OwnerId = 3, CorpsId = 3, X = 17, Y = 1 }],
        Officers = [.. basis.Officers, new("requester", new(101, 3, home, new(30, 30, 30, 30), false) { Status = OfficerStatus.Ruler })],
        RegionCityIds = new(basis.RegionCityIds) { [home] = home },
        RegionNameKeys = new(basis.RegionNameKeys) { [home] = "requester" },
        Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 3, 101, new(1000, 1000)) { IsRoot = true }] },
        Military = basis.Military! with { Places = basis.Military.Places.Add(new(home, new(87, 7), new(1, 1))) }
    };

    internal static WorldSnapshot WithPromise(WorldSnapshot world, int remaining = 19, int target = 2) => world with
    {
        Simulation = world.Simulation with
            { AttackRequests = [new(1, 3, TargetSettlementId: target, TargetForceId: 2, RemainingXun: remaining)] }
    };

    internal static ScenarioInitialState Create(int people = 12)
    {
        var basis = G01ScenarioTests.Fixture();
        return basis with
        {
            Settlements = [basis.Settlements[0] with { Soldiers = 90000, Morale = 100, DraftPopulation = 100000 },
                basis.Settlements[1] with { X = 13, Y = 1, Soldiers = 1000, Morale = 100 }],
            Officers = Enumerable.Range(1, people).Select(id => new OfficerInitialState($"person.{id}",
                new OfficerState(id, 1, 1, new(90, 80, 70, 95), false) { Status = id == 1 ? OfficerStatus.Ruler : OfficerStatus.Serving,
                    BirthYear = 160 }.WithLoyalty(1, 100))).Append(new("enemy", new(100, 2, 2, new(30, 30, 30, 30), false)
                    { Status = OfficerStatus.Ruler, BirthYear = 160 })).ToArray(),
            Forces = basis.Forces.Select(f => f.Id == 2 ? f with { LeaderId = 100 } : f).ToArray(),
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c with
                { LeaderId = c.Id == 1 ? 1 : 100, Treasury = new(100000, 100000) }).ToArray(), Relations = [new(1, 2, 0)] },
            CityConnections = [new(1, 2), new(2, 1)], RegionCityIds = new() { [1] = 1, [2] = 2 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2" },
            Military = new(20, 3, Enumerable.Repeat(0, 60).ToImmutableArray(), [new(0, 1, null)],
                [new(400, 10, 100, 30000, 5, new(1, 1), TravelMode.Land)
                    { Combat = new(30, 300, 300, 30, 10), Attack = new(1, true),
                        Positions = San9.Tests.FormationTestData.Layout(Enumerable.Repeat(BattleRank.Middle, 5).ToImmutableArray()) },
                 new(500, 10, 0, 30000, 5, new(1, 1), TravelMode.Land)],
                [new(1, new(7, 7), new(1, 1)) { Combat = new(1, 1, 1, 1, 10) },
                 new(2, new(67, 7), new(1, 1)) { Combat = new(1, 1, 1, 1, 10) }])
                    { TransportFormations = new(500, null),
                        RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 10 ? 1 : 2)).ToImmutableArray() },
            AiPolicy = AiDefinition.Default with { Advanced = true,
                Military = new() { Formations = new Dictionary<AiFormationRole, int>
                    { [AiFormationRole.March] = 400, [AiFormationRole.Defense] = 400 }.ToImmutableDictionary() },
                WorkRules = AiDefinition.Default.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Value with { OpeningWaitDays = 0, PeriodDays = 0 }) }
        };
    }
}
