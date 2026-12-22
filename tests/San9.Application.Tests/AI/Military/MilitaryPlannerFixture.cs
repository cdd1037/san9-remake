using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.AI.Military;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public abstract class MilitaryPlannerFixture
{
    protected static ScenarioInitialState Fixture(int people = 12) => MilitaryScenario.Create(people);

    protected static WorldSnapshot BarbarianSource(WorldSnapshot world) => world with
    {
        Forces = world.Forces.Select(f => f.Id == 1 ? f with { IsBarbarian = true } : f).ToImmutableArray()
    };

    protected static WorldSnapshot PlayerOpponent(WorldSnapshot world) => world with
    {
        Simulation = world.Simulation with
        {
            Controls = world.Simulation.Controls.Select(c => c.ForceId == 2
                ? c with { Kind = ControllerKind.Player } : c).ToImmutableArray()
        }
    };

    protected static WorldSnapshot WithPlayerSeats(WorldSnapshot world, params int[] players) => world with
    {
        Simulation = world.Simulation with
        {
            Controls = world.Simulation.Controls.Select(c => c with
                { Kind = players.Contains(c.ForceId) ? ControllerKind.Player : ControllerKind.Automatic }).ToImmutableArray()
        }
    };

    protected sealed class Harness
    {
        internal SimulationEngine Engine { get; }
        internal MilitaryPlanner Military { get; }
        internal AiState State { get; }
        internal List<GameCommand> Commands { get; } = [];

        internal DeployUnitCommand SingleDeployment() => Assert.IsType<DeployUnitCommand>(Assert.Single(Commands));

        internal Harness(ScenarioInitialState content, Func<WorldSnapshot, WorldSnapshot>? change = null, Func<int, int>? draw = null, bool reject = false,
            Func<GameCommand, bool>? rejectCommand = null, bool automaticContext = false, int corpsId = 1)
        {
            var definition = new ScenarioSessionDefinition(content);
            var world = definition.CreateWorld(190).CreateSnapshot();
            world = world with
            {
                Settlements = world.Settlements.Select(s => s with { Soldiers = content.Settlements.Single(p => p.Id == s.Id).Soldiers }).ToArray(),
                Corps = content.Information.Corps,
                Simulation = world.Simulation with { Boundary = SimulationBoundary.Stable }
            };
            Engine = GameSession.EngineFactory(content)(WorldState.Restore(change?.Invoke(world) ?? world));
            if (automaticContext) Engine.ConfigureCompanion(new() { PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
            var context = new CommandContext(automaticContext ? CorpsControl.ControllerId(corpsId) : "player");
            var rules = definition.Rules.Military!;
            Military = new(Engine, content, rules, definition.Rules,
                new(content, rules), corpsId, context, new AiRandom(draw ?? (_ => 0)), (command, prepared) =>
            {
                Commands.Add(command);
                if (reject || rejectCommand?.Invoke(command) == true) return false;
                var result = prepared is null ? Engine.Execute(context, command) : Engine.Execute(context, (DeployUnitCommand)command, prepared);
                Assert.True(result.Submission.Accepted, $"{command}: {result.Submission.Rejection}");
                return true;
            });
            State = AiState.Create(content) with { Corps = [new(corpsId, AiMode.TargetForce, 2, null)] };
        }
        internal AiWorkReport Run(AiWork work, int limit = 20, AiGroup group = AiGroup.Unassigned)
        {
            var state = State with { Forces = State.Forces.Select(f => f.ForceId == 1 ? f with { Group = group } : f).ToImmutableArray() };
            return Military.Run(work, limit, state, state.Corps[0]);
        }
    }

    protected static WorldSnapshot EnemyArmy(WorldSnapshot world, int wait = 0, int target = 1) => world with
    {
        Officers = world.Officers.Select(p => p.Id == 100 ? p with { SettlementId = null, UnitId = 900 } : p).ToImmutableArray(),
        Units = [new(900, 2, new(57, 7), 20000) { FormationId = 400, CommanderId = 100, Morale = 100,
            CorpsId = 2, ServicePlaceId = 2, Order = new(MilitaryOrderKind.AttackSettlement, null, target),
            DepartureDaysRemaining = wait, MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(100, BattleRank.Middle)) }],
        Simulation = world.Simulation with { NextUnitId = 901 }
    };

    protected static ScenarioInitialState WithConstruction(ScenarioInitialState content) => content with
    {
        UnbuiltPlaces = [new(3, new(27, 7))],
        RegionCityIds = new(content.RegionCityIds) { [3] = 1 },
        RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
        Military = content.Military! with
        {
            Formations = content.Military.Formations.Add(new(600, 10, 0, 30000, 5, new(1, 1), TravelMode.Land)
                { Combat = content.Military.Formations[0].Combat }),
            ConstructionFormations = new(600, null),
            Facilities = [new(700, 1000, 100, new(1, 1), 0, true, true, true, 30000, null, null, null, [])],
            Places = content.Military.Places.Select(p => p with { FacilityTypeId = 700 }).ToImmutableArray(),
            ConstructionSites = [new(3, new(27, 7), [700])],
            RegionIds = content.Military.RegionIds.Select((id, i) => i % 20 is >= 4 and <= 8 ? (int?)3 : id).ToImmutableArray()
        }
    };

    protected static MilitaryOrder EnemyConstruction() => new(MilitaryOrderKind.Construct, null, null)
        { Construction = new(3, 700, new(27, 7), 100) };

    protected static ScenarioInitialState WithNavalFormations(ScenarioInitialState content, bool harbor = false) => content with
    {
        Settlements = content.Settlements.Select(s => s.Id == 2 && harbor ? s with { Kind = SettlementKind.Facility } : s).ToArray(),
        RegionCityIds = harbor ? new() { [1] = 1, [2] = 1 } : content.RegionCityIds,
        CityConnections = harbor ? [] : content.CityConnections,
        Military = content.Military! with
        {
            BasicNavalFormationId = 800,
            Formations = content.Military.Formations.Add(content.Military.Formations[0] with { Id = 800, TravelMode = TravelMode.Water })
                .Add(content.Military.Formations[0] with { Id = 801, TravelMode = TravelMode.Water }),
            Facilities = [new(700, 0, 500, new(1, 1), 0, false, true, true, 500000, null, null, null, []) { IsHarbor = true },
                new(701, 0, 500, new(1, 1), 0, false, true, true, 500000, null, null, null, [])],
            Places = content.Military.Places.Select(p => p with { FacilityTypeId = p.Id == 2 && harbor ? 700 : 701 }).ToImmutableArray()
        },
        AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with { NavalPriority = [801] } }
    };

    protected static ScenarioInitialState WaveFixture(int people, uint defenders, int personality = 0, bool aggressive = false)
    {
        var basis = Fixture(people);
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id == 1
                ? o with { State = o.State with { Personality = personality } } : o).ToArray(),
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { AggressiveRulerIds = aggressive ? [1] : [] } }
        };
    }

    protected static ScenarioInitialState SupportReliefFixture(int people = 1, bool facility = false)
    {
        var basis = Fixture(people);
        return basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 1 && facility ? s with { Kind = SettlementKind.Facility } : s),
                basis.Settlements[0] with { Id = 3, X = 5, Soldiers = 1000 }],
            RegionCityIds = new() { [1] = facility ? 3 : 1, [2] = 2, [3] = facility ? 3 : 1 },
            CityConnections = facility ? [new(3, 2), new(2, 3)] : basis.CityConnections,
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "relief" },
            Military = basis.Military! with
            {
                Facilities = [new(700, 1000, 100, new(1, 1), 0, true, true, true, 100000, null, null, null, [])],
                Places = basis.Military.Places.Select(p => p with { FacilityTypeId = 700 }).ToImmutableArray()
                    .Add(new(3, new(27, 7), new(1, 1)) { FacilityTypeId = 700, Combat = new(1, 1, 1, 1, 10) }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 2 ? 1 : i % 20 < 10 ? 3 : 2)).ToImmutableArray()
            }
        };
    }

    // Route and officer tests need a real supply shortage, independent of optional staging.
    protected static ScenarioInitialState UnderstockedFront()
    {
        var content = Fixture();
        return content with
        {
            Settlements = content.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 30000 } : s).ToArray()
        };
    }

    protected static ScenarioInitialState SplitTransportFixture()
    {
        var c = Fixture();
        return c with
        {
            Settlements = c.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 39000, SoldierCapacity = 250000 } :
                s with { Soldiers = 300000 }).Append(c.Settlements[0] with { Id = 3, X = 3, Soldiers = 100000 }).ToArray(),
            Officers = c.Officers.Select(p => p.State.Id is >= 2 and <= 6 ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray(),
            CityConnections = [new(1, 2), new(2, 1), new(3, 1)],
            RegionCityIds = new(c.RegionCityIds) { [3] = 3 }, RegionNameKeys = new(c.RegionNameKeys) { [3] = "rear" },
            Military = c.Military! with { Places = c.Military.Places.Add(new(3, new(17, 7), new(1, 1))),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 == 3 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray() }
        };
    }

    protected static ScenarioInitialState Logistics(uint garrison, bool forwardDonor = false)
    {
        var basis = SplitTransportFixture();
        return basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id switch
                {
                    1 => s with { Soldiers = garrison },
                    2 => s with { Soldiers = 40000 },
                    3 => s with { Soldiers = 80000 },
                    _ => s
                }), basis.Settlements[2] with { Id = 4, X = 5, Soldiers = forwardDonor ? 0u : 50000u, Morale = forwardDonor ? 0 : 100 }],
            Officers = basis.Officers.Select(p => p.State.OwnerId != 1 || p.State.Id == 1 ? p :
                p with { State = p.State with { SettlementId = p.State.Id <= 6 ? 3 : 4 } }).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [4] = 4 },
            RegionNameKeys = new(basis.RegionNameKeys) { [4] = "second-rear" },
            CityConnections = [.. basis.CityConnections, new(4, 1), new(1, 3)],
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(4, new(27, 7), new(1, 1))),
                RegionIds = basis.Military.RegionIds.Select((id, i) =>
                    forwardDonor && i == 3 ? 2 : i % 20 == 5 ? 4 : id).ToImmutableArray()
            }
        };
    }
}
