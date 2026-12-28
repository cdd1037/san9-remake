using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.AI.Personnel;
using San9.Application.AI.Planning;
using San9.Application.AI.Strategy;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Personnel;

public sealed partial class PersonnelPlannerTests
{
    private static ScenarioInitialState Fixture()
    {
        var content = G01ScenarioTests.Fixture();
        return content with
        {
            Officers = content.Officers.Select(o => o with { State = o.State.WithLoyalty(o.State.OwnerId!.Value, 100)
                .WithLoyalty(o.State.OwnerId == 1 ? 2 : 1, 100) with
                { Status = o.State.Id is 1 or 4 ? OfficerStatus.Ruler : OfficerStatus.Serving, BirthYear = 170 } }).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c with { Treasury = new(10000, 50000) }).ToArray(), Relations = [new(1, 2, 50)] },
            CityConnections = [new(1, 2), new(2, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2" },
            AiPolicy = AiDefinition.Default with { Advanced = true,
                WorkRules = AiDefinition.Default.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Value with { OpeningWaitDays = 0, PeriodDays = 0 }) }
        };
    }

    private sealed class Harness
    {
        internal SimulationEngine Engine { get; }
        internal PersonnelPlanner Personnel { get; }
        internal AiState State { get; }
        internal List<GameCommand> Commands { get; } = [];
        internal List<DomainEvent> Events { get; } = [];
        internal Harness(ScenarioInitialState content, Func<int, int>? draw = null, bool reject = false, int corpsId = 1,
            Func<WorldSnapshot, WorldSnapshot>? change = null)
        {
            var definition = new ScenarioSessionDefinition(content);
            var initial = definition.CreateWorld(190).CreateSnapshot();
            initial = change?.Invoke(initial) ?? initial;
            Engine = GameSession.EngineFactory(content)(WorldState.Restore(initial with
                { Simulation = initial.Simulation with { Boundary = SimulationBoundary.Stable } }));
            if (corpsId == 2) Engine.EndControl(new("player"));
            var context = new CommandContext(corpsId == 1 ? "player" : "ai:2");
            Personnel = new(Engine, definition, corpsId, new(content, null, Engine.Snapshot), context, new AiRandom(draw ?? (_ => 0)), command =>
            {
                Commands.Add(command);
                if (reject) return false;
                var result = Engine.Execute(context, command);
                Events.AddRange(result.Events);
                Assert.True(result.Submission.Accepted, $"{command}: {result.Submission.Rejection}");
                return result.Submission.Accepted;
            });
            State = AiState.Create(content) with { Corps = [new(corpsId, corpsId == 1 ? 2 : 1)] };
        }
        internal AiWorkReport Run(AiWork work, int attempts = 3, IReadOnlyDictionary<int, long>? quotas = null,
            AiState? state = null) => Personnel.Run(work, attempts, state ?? State, quotas ?? ImmutableDictionary<int, long>.Empty);
    }

    [Theory]
    [InlineData(AiWork.MoveOfficers, false)]
    [InlineData(AiWork.MoveOfficers, true)]
    [InlineData(AiWork.Search, false)]
    [InlineData(AiWork.Search, true)]
    [InlineData(AiWork.RecruitLocal, false)]
    [InlineData(AiWork.RecruitLocal, true)]
    [InlineData(AiWork.RecruitEnemy, false)]
    [InlineData(AiWork.RecruitEnemy, true)]
    public void BlockedSourcesDoNotConsumePersonnelAttempts(AiWork work, bool engaged)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { X = 3, Y = 1 }, basis.Settlements[0] with { Id = 3, X = 5 }],
            Officers = [.. basis.Officers, new("free", new(200, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Free }),
                new("undiscovered", new(201, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Undiscovered })],
            Military = new(20, 3, Enumerable.Repeat(0, 60).ToImmutableArray(), [new(0, 1, null)],
                [new(400, 10, 0, 30000, 1, new(1, 1), TravelMode.Land)
                    { Combat = new(10, 10, 10, 10, 50), Attack = new(10, true), Positions = San9.Tests.FormationTestData.Layout([BattleRank.Middle]) }],
                [new(1, new(7, 7), new(1, 1)) { Combat = new(10, 10, 10, 10, 50) }, new(2, new(17, 7), new(1, 1)), new(3, new(27, 7), new(1, 1))])
        };
        var h = new Harness(content, change: w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = engaged ? 0 : 5 } : s).ToArray(),
            Units = engaged ? [new(900, 2, new(9, 7), 1000) { FormationId = 400, Morale = 100,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 1) }] : [],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(engaged, MilitaryEngagementQuery.Capture(h.Engine.Snapshot, new(content.Military!)).Settlements.Contains(1));
        var before = h.Engine.Snapshot;
        var report = h.Run(work, quotas: new Dictionary<int, long> { [1] = 1, [3] = 1 });
        Assert.Equal(0, report.Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void ConfusedDestinationCanReceivePersonnelAndConfusedHomeCanReward()
    {
        var basis = Fixture();
        var content = basis with { Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 3, X = 5 }] };
        var moving = new Harness(content, change: w => w with { Settlements = w.Settlements.Select(s => s.Id == 3
            ? s with { ConfusionDaysRemaining = 5 } : s).ToArray() });
        Assert.Equal(1, moving.Run(AiWork.MoveOfficers,
            quotas: new Dictionary<int, long> { [1] = 2, [3] = 1 }).Submitted);
        Assert.Equal(3, Assert.IsType<MoveOfficersCommand>(Assert.Single(moving.Commands)).DestinationId);
        var rewarding = new Harness(basis, change: w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = 5 } : s).ToArray(),
            Officers = w.Officers.Select(p => p.Id == 2 ? p.WithLoyalty(1, 80) : p).ToArray()
        });
        Assert.Equal(1, rewarding.Run(AiWork.Reward).Submitted);
        Assert.IsType<RewardOfficerCommand>(Assert.Single(rewarding.Commands));
    }

    [Theory]
    [InlineData(80, 80, 3)]
    [InlineData(79, 80, null)]
    [InlineData(80, 79, null)]
    public void AdviserCanBeTheOnlyOrdinaryOfficerIfQualified(int loyalty, int intelligence, int? expectedAdviser)
    {
        var content = Fixture();
        var h = new Harness(content with
        {
            Officers = content.Officers.Where(o => o.State.Id != 2).Select(o => o.State.Id == 3
                ? o with { State = o.State.WithLoyalty(1, loyalty) with { BaseAbilities = new(40, intelligence, 70, 60) } }
                : o).ToArray()
        });
        var report = h.Run(AiWork.Adviser);
        Assert.Equal(AiWorkEnd.Completed, report.End);
        Assert.Equal(expectedAdviser.HasValue ? 1 : 0, report.Submitted);
        Assert.Equal(expectedAdviser, h.Engine.Snapshot.Forces.Single(f => f.Id == 1).AdviserId);
    }

    [Fact]
    public void AdviserUsesCurrentIntelligenceLoyaltyAndStableTies()
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Concat(Enumerable.Range(10, 2).Select(id => new OfficerInitialState($"officer.{id}",
            content.Officers[1].State with { Id = id, BaseAbilities = new(50, 90, 50, 50) }))).ToArray() };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Adviser).Submitted);
        Assert.Equal(10, h.Engine.Snapshot.Forces.Single(f => f.Id == 1).AdviserId);
        var disloyal = new Harness(content with { Officers = content.Officers.Select(o => o.State.Id >= 10 ?
            o with { State = o.State.WithLoyalty(1, 79) } : o).ToArray() });
        Assert.Equal(1, disloyal.Run(AiWork.Adviser).Submitted);
        Assert.Equal(3, Assert.IsType<AppointAdviserCommand>(Assert.Single(disloyal.Commands)).OfficerId);
    }

    [Theory]
    [InlineData(115, 3)]
    [InlineData(114, 2)]
    public void SoleChallengerMustOutrankIncumbentInIntelligence(int incumbentIntelligence, int expected)
    {
        var content = Fixture();
        var h = new Harness(content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 3 } : f).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id switch
            {
                2 => o with { State = o.State with { StatusStartYear = 190, BaseAbilities = new(50, 115, 50, 50) } },
                3 => o with { State = o.State with { Status = OfficerStatus.Strategist,
                    StatusStartYear = 170, BaseAbilities = new(50, incumbentIntelligence, 50, 50) } },
                _ => o
            }).ToArray()
        });
        Assert.Equal(expected == 3 ? 0 : 1, h.Run(AiWork.Adviser).Submitted);
        Assert.Equal(expected, h.Engine.Snapshot.Forces.Single(f => f.Id == 1).AdviserId);
    }

    private static Harness DeployedOfficer(uint soldiers, int loyalty = 100, uint money = 10000)
    {
        var basis = Fixture();
        var content = basis with
        {
            Information = basis.Information with { Offices = [new(901, "office.a", 15000, 10) { GovernorPriority = 4 },
                new(902, "office.b", 10000, 10) { GovernorPriority = 3 }] },
            Officers = basis.Officers.Select(o => o.State.Id == 3 ? o with { State = o.State with { OfficeId = 901 } } : o).ToArray(),
            Military = new(4, 3, Enumerable.Repeat(0, 12).ToImmutableArray(), [new(0, 1, null)],
                [new(400, 10, 0, 30000, 1, new(1, 1), TravelMode.Land)
                    { Positions = San9.Tests.FormationTestData.Layout([BattleRank.Middle]) }],
                [new(1, new(7, 7), new(1, 1)), new(2, new(12, 12), new(1, 1))])
        };
        return new Harness(content, change: w => w with
        {
            Corps = w.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(money, 50000) } : c).ToArray(),
            Officers = w.Officers.Select(p => p.Id == 3 ? p.WithLoyalty(1, loyalty) with
                { SettlementId = null, UnitId = 900, IsCommander = false } : p).ToArray(),
            Units = [new(900, 1, new(9, 7), soldiers) { FormationId = 400, ServicePlaceId = 1, CommanderId = 3,
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(3, BattleRank.Middle)) }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
    }

    [Theory]
    [InlineData(9000, 901, 902)]
    [InlineData(12000, 902, 901)]
    public void AutomaticOfficesPreserveDeployedCapacityWithoutBlockingOtherAppointments(uint soldiers, int home, int field)
    {
        var h = DeployedOfficer(soldiers);
        Assert.Equal(1, h.Run(AiWork.Offices).Submitted);
        Assert.Equal(home, h.Engine.Snapshot.Officers.Single(p => p.Id == 2).OfficeId);
        Assert.Equal(field, h.Engine.Snapshot.Officers.Single(p => p.Id == 3).OfficeId);
        Assert.Equal(soldiers, Assert.Single(h.Engine.Snapshot.Units).Soldiers);
    }

    [Fact]
    public void EquivalentOfficesKeepTheirIncumbentsAndFillOnlyVacancies()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Offices = [new(901, "office.a", 15000, 10) { GovernorPriority = 4 },
                new(902, "office.b", 15000, 10) { GovernorPriority = 3 }] },
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Acted = true } } :
                o.State.Id == 3 ? o with { State = o.State with { OfficeId = 901 } } : o).ToArray()
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Offices).Submitted);
        var assignments = Assert.IsType<AssignOfficesCommand>(Assert.Single(h.Commands)).Assignments;
        Assert.Equal(new OfficeAssignment(2, 902), Assert.Single(assignments));
        Assert.Equal(0, h.Run(AiWork.Offices).Submitted);
        Assert.Single(h.Commands);
    }

    [Theory]
    [InlineData(75, 2)]
    [InlineData(76, 3)]
    public void OfficeChallengerMustOvercomeIncumbencyWithoutInjuryOfficeOrSeniorityDistortion(int challenger, int winner)
    {
        var basis = Fixture();
        var h = new Harness(basis with
        {
            Information = basis.Information with { Offices = [new(901, "office.civil", 10000, 10)
                { AppointmentGroup = OfficeAppointmentGroup.Civil, AbilityBonuses = new(0, 4, 4, 0) }] },
            Officers = basis.Officers.Select(o => o.State.Id switch
            {
                2 => o with { State = o.State with { OfficeId = 901, BaseAbilities = new(50, 70, 75, 40),
                    StatusStartYear = 170, Injury = 3 } },
                3 => o with { State = o.State with { BaseAbilities = new(50, challenger, 75, 40), StatusStartYear = 190 } },
                _ => o
            }).ToArray()
        });
        h.Run(AiWork.Offices);
        Assert.Equal(winner, h.Engine.Snapshot.Officers.Single(p => p.OfficeId == 901).Id);
        Assert.Equal(0, h.Run(AiWork.Offices).Submitted);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(8, false)]
    public void SpecialOfficesFollowPeerageEvenAfterRulerActs(int rankId, bool canAppoint)
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { RankId = rankId } : f).ToArray(),
            Information = content.Information with
            {
                Ranks = [new(0, "rank.emperor", 30000, 0, 0, 8), new(8, "rank.none", 10000, 0, 0, 0)],
                Offices = [new(901, "office.special", 20000, 10)
                    { GovernorPriority = 4, RequiredRankId = 0, FillBeforeOrdinaryOffices = true, AbilityBonuses = new(5, 5, 5, 5) }]
            },
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Acted = true } } : o).ToArray()
        };
        var h = new Harness(content);
        h.Run(AiWork.Offices);
        Assert.Equal(canAppoint, h.Engine.Snapshot.Officers.Any(p => p.OwnerId == 1 && p.OfficeId == 901));
        Assert.True(h.Engine.Snapshot.Officers.Single(p => p.Id == 1).Acted);
    }

    [Theory]
    [InlineData(635, 0)]
    [InlineData(636, 1)]
    [InlineData(2000, 2)]
    public void UrgentRewardsReservePayrollAndFiveHundredAndStopAtTwoExtras(int money, int expected)
    {
        var basis = Fixture();
        // Four unappointed officers at one gold per xun, nine xun until revenue.
        var h = new Harness(basis with
        {
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c.Id == 1
                ? c with { Treasury = new((uint)money, 50000) } : c).ToArray() },
            Officers = [.. basis.Officers.Select(o => o.State.Id is 2 or 3
                ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 90 : 99) } : o),
                new("a", basis.Officers[2].State.WithLoyalty(1, 70) with { Id = 10 }),
                new("b", basis.Officers[2].State.WithLoyalty(1, 80) with { Id = 11 })]
        });
        Assert.Equal(expected, h.Run(AiWork.Reward).Submitted);
        Assert.Equal(new[] { 10, 11 }.Take(expected), h.Commands.Cast<RewardOfficerCommand>().Select(c => c.OfficerId));
    }

    [Fact]
    public void FieldCommanderQualifiesForEmergencyRewardWithoutAStationOrHighAbility()
    {
        var h = DeployedOfficer(1000, loyalty: 90, money: 1000);
        Assert.Equal(1, h.Run(AiWork.Reward).Submitted);
        Assert.Equal(3, Assert.IsType<RewardOfficerCommand>(Assert.Single(h.Commands)).OfficerId);
    }

    [Fact]
    public void RewardPrioritizesUrgentOfficersBeforeToppingOffLoyalty()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(2100, 50000) } : c).ToArray() },
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 30 : 99) } : o).ToArray()
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.Reward).Submitted);
        Assert.Equal(2, Assert.IsType<RewardOfficerCommand>(Assert.Single(h.Commands)).OfficerId);
        Assert.Equal(2000u, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        var before = h.Engine.Snapshot;
        Assert.Equal(0, h.Run(AiWork.Reward).Submitted);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void GrantUsesSharedRetentionPoolAndConfiscationKeepsStrongestNonexclusiveItem()
    {
        var content = Fixture();
        var items = new[] { new TreasureDefinition(901, "item.a", 0, 10, null), new(902, "item.b", 0, 20, null),
            new(903, "item.c", 0, 30, null) };
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State.WithLoyalty(1, 70) } : o).ToArray(),
            Information = content.Information with { Treasures = items,
                TreasureStates = items.Select(i => new TreasureState(i.Id, new OfficerTreasurePlacement(1))).ToArray() }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.GrantTreasure).Submitted);
        var grant = Assert.IsType<GrantTreasureCommand>(Assert.Single(h.Commands));
        Assert.Equal(902, grant.TreasureId);
        Assert.Equal(2, grant.OfficerId);
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State.WithLoyalty(1, 50) } : o).ToArray(),
            Information = content.Information with { Treasures = items.Select(i => i.Id == 901 ? i with { FavoredOwnerIds = [2] } : i).ToArray(),
                TreasureStates = items.Select(i => new TreasureState(i.Id, new OfficerTreasurePlacement(2))).ToArray() }
        };
        h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.ConfiscateTreasure).Submitted);
        Assert.Equal(902, Assert.IsType<ConfiscateTreasureCommand>(Assert.Single(h.Commands)).TreasureId);
        Assert.All(h.Engine.Snapshot.Treasures.Where(t => t.Id != 902), t => Assert.Equal(2, t.HolderId));
    }

    [Fact]
    public void GrantSkipsOverloadedRecipientButRespectsRulerPersonality()
    {
        var content = Fixture();
        var items = Enumerable.Range(900, 8).Select(id => new TreasureDefinition(id, $"item.{id}", 0, id - 899, null)).ToArray();
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 70 : 80) } : o).ToArray(),
            Information = content.Information with { Treasures = items,
                TreasureStates = items.Select((i, index) => new TreasureState(i.Id, new OfficerTreasurePlacement(index < 5 ? 2 : 1))).ToArray() }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(AiWork.GrantTreasure).Submitted);
        Assert.Equal(3, Assert.IsType<GrantTreasureCommand>(Assert.Single(h.Commands)).OfficerId);
        content = content with { Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Righteousness = 5, Ambition = 11 } } : o).ToArray() };
        h = new Harness(content);
        Assert.Equal(AiWorkEnd.PreparationFailed, h.Run(AiWork.GrantTreasure).End);
    }

    [Theory]
    [InlineData(80, false, 1)]
    [InlineData(100, false, 0)]
    [InlineData(80, true, 0)]
    public void GrantChecksNetAbilityGainAndKeepsLastMount(int loyalty, bool betterBook, int expected)
    {
        var content = Fixture();
        TreasureDefinition Book(int id, int intelligence) => new(id, $"book.{id}", 0, 10, null)
        {
            AbilityBonuses = new(0, intelligence, 0, 0), RetentionGroup = TreasureRetentionGroup.Intelligence
        };
        TreasureDefinition[] items = [
            new(900, "mount", 0, 20, null) { EscapeMount = true }, new(901, "kept", 0, 30, null),
            Book(902, 5), Book(903, 8), Book(904, 7)];
        var h = new Harness(content with
        {
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3
                ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 70 : loyalty) } : o).ToArray(),
            Information = content.Information with
            {
                Treasures = items,
                TreasureStates = items.Where(i => i.Id != 904 || betterBook)
                    .Select(i => new TreasureState(i.Id, new OfficerTreasurePlacement(i.Id == 904 ? 3 : 1))).ToArray()
            }
        }, draw: _ => throw new InvalidOperationException("Grant ranking must be deterministic."));
        Assert.Equal(expected, h.Run(AiWork.GrantTreasure).Submitted);
        if (expected == 0) return;
        var grant = Assert.IsType<GrantTreasureCommand>(Assert.Single(h.Commands));
        Assert.Equal(902, grant.TreasureId);
        Assert.Equal(3, grant.OfficerId);
    }

    [Theory]
    [InlineData(90, false, false, 0)]
    [InlineData(95, false, false, 1)]
    [InlineData(95, true, false, 0)]
    [InlineData(95, false, true, 0)]
    public void UniqueTacticNeedsBetterUserWithoutWastingPrimaryBonus(int war, bool equipped, bool book, int expected)
    {
        var content = Fixture();
        TreasureDefinition[] items = [
            new(900, "tactic", 0, 20, 1) { AbilityBonuses = book ? new(0, 5, 0, 0) : default },
            new(901, "kept", 0, 30, null), new(902, "reserved", 0, 5, null) { AutomaticDiplomacyOfferAllowed = false }];
        var h = new Harness(content with
        {
            Military = new(3, 3, [0, 0, 0, 0, 0, 0, 0, 0, 0], [new(0, 1, null)], [],
                [new(1, content.Settlements[0].Position, new(1, 1)), new(2, content.Settlements[1].Position, new(1, 1))])
                { Tactics = [new(1, 0, TacticEffect.Martial, 10, 1, 0, true, false, [])] },
            Officers = content.Officers.Select(o => o.State.Id switch
            {
                1 when equipped => o with { State = o.State with { EquippedTacticId = 1 } },
                2 => o with { State = o.State.WithLoyalty(1, 70) with { BaseAbilities = new(war, 60, 100, 70) } },
                _ => o
            }).ToArray(),
            Information = content.Information with
            {
                Treasures = items,
                TreasureStates = items.Select(i => new TreasureState(i.Id, new OfficerTreasurePlacement(1))).ToArray()
            }
        });
        Assert.Equal(expected, h.Run(AiWork.GrantTreasure).Submitted);
    }

    [Theory]
    [InlineData(19, 60, false, true)]
    [InlineData(20, 60, false, false)]
    [InlineData(19, 61, false, false)]
    [InlineData(100, 60, true, true)]
    public void CaptiveConfiscationUsesRelationshipBandAndRecruitingLoyalty(int relation, int loyalty, bool unaffiliated, bool eligible)
    {
        var content = Fixture();
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State.WithLoyalty(1, loyalty) with
                { OwnerId = unaffiliated ? null : 2, Status = OfficerStatus.Captive, SettlementId = 1 } } : o).ToArray(),
            Information = content.Information with { Relations = [new(1, 2, relation)],
                Treasures = [new(901, "item.a", 0, 10, null), new(902, "item.b", 0, 20, null)],
                TreasureStates = [new(901, new OfficerTreasurePlacement(5)), new(902, new OfficerTreasurePlacement(5))] }
        };
        var h = new Harness(content);
        Assert.Equal(eligible ? 1 : 0, h.Run(AiWork.ConfiscateTreasure).Submitted);
        if (eligible) Assert.Equal(901, Assert.IsType<ConfiscateTreasureCommand>(Assert.Single(h.Commands)).TreasureId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocalRecruitUsesTargetFirstMaximumAbilityOrderConsumesRejectedPairAndKeepsRawScoresAbove100(bool reject)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State.WithLoyalty(2, 20) with
                { Status = OfficerStatus.Captive, SettlementId = 1, BaseAbilities = new(110, 40, 40, 40) } } :
            o.State.Id == 6 ? o with { State = o.State with { Status = OfficerStatus.Free, OwnerId = null, SettlementId = 1 } } : o).ToArray() };
        var h = new Harness(content, reject: reject);
        var freePreview = h.Engine.GetPersonnelJourney(1, 1, 6, PersonnelJourneyKind.Recruit);
        Assert.True(freePreview.Available, freePreview.ToString());
        Assert.True(h.Engine.GetRecruitmentThreshold(1, 6) >= 20, h.Engine.GetRecruitmentThreshold(1, 6).ToString());
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.RecruitLocal, 2);
        var commands = h.Commands.Cast<RecruitOfficersCommand>().ToArray();
        Assert.Equal(2, commands.Length);
        Assert.Equal(5, commands[0].TargetOfficerId);
        Assert.Equal(2, Assert.Single(commands[0].OfficerIds));
        Assert.True(h.Engine.GetRecruitmentThreshold(2, 5) > 100);
        Assert.NotEqual(Assert.Single(commands[0].OfficerIds), Assert.Single(commands[1].OfficerIds));
        Assert.NotEqual(commands[0].TargetOfficerId, commands[1].TargetOfficerId);
        Assert.Equal(reject ? 2 : 0, report.Rejected);
        if (reject) StateAssert.Equal(before, h.Engine.Snapshot);
        else Assert.Equal(2, h.Engine.Snapshot.Simulation.Tasks.Count(t => t.Kind == "personnel-recruit"));
    }

    [Theory]
    [InlineData(AiWork.RecruitEnemy, 2)]
    [InlineData(AiWork.RecruitLocal, 3)]
    public void EqualRecruitmentThresholdsUseTheWorkSpecificSourceOrder(AiWork work, int actor)
    {
        var h = new Harness(Fixture(), change: world => world with
        {
            Officers = world.Officers.Select(p => p.Id switch
            {
                1 => p with { Acted = true },
                2 or 3 => p with { HasRecruitmentPoliticsBonus = true,
                    BaseAbilities = p.BaseAbilities with { Politics = p.Id == 2 ? 50 : 90 } },
                5 when work == AiWork.RecruitLocal => p with { OwnerId = null, SettlementId = 1, Status = OfficerStatus.Free },
                5 => p.WithLoyalty(2, 20),
                _ => p
            }).ToArray()
        });
        int? Score(int id) => h.Engine.GetPersonnelJourney(1, id, 5, PersonnelJourneyKind.Recruit).RecruitmentThreshold;
        Assert.Equal(Score(2), Score(3));
        Assert.Equal(1, h.Run(work, 1).Submitted);
        Assert.Equal(actor, Assert.Single(Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands)).OfficerIds));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnemyRecruitUsesLoyaltyOrderAndPoliticsFloorWithOrWithoutADirectedPlace(bool directed)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id is 5 or 6 ?
                o with { State = o.State.WithLoyalty(2, o.State.Id == 5 ? 90 : 20) } :
                o.State.Id == 2 ? o with { State = o.State with { BaseAbilities = new(50, 50, 44, 50) } } : o).ToArray() };
        var h = new Harness(content);
        var state = h.State with { Corps = [new(1, TargetSettlementId: directed ? 2 : null)] };
        var preview = h.Engine.GetPersonnelJourney(1, 1, 6, PersonnelJourneyKind.Recruit);
        Assert.True(preview.Available, preview.ToString());
        Assert.Equal(1, h.Run(AiWork.RecruitEnemy, 1, state: state).Submitted);
        var recruit = Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands));
        Assert.Equal(6, recruit.TargetOfficerId);
        Assert.NotEqual(2, Assert.Single(recruit.OfficerIds));

        var friendly = new Harness(content, change: w => w with { Relations = [new(1, 2, 60)] });
        var blocked = friendly.Run(AiWork.RecruitEnemy, 1, state: state);
        Assert.Equal(directed ? AiWorkEnd.IneligibleOpponent : AiWorkEnd.NoOpponent, blocked.End);
        Assert.Empty(friendly.Commands);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    public void InfeasibleRecruitmentConsumesEmptyBudgetWithoutCommandsDrawsOrStateChanges(int attempts)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id is 5 or 6
            ? o with { State = o.State.WithLoyalty(2, 20).WithLoyalty(1, 0) } : o).ToArray() };
        var h = new Harness(content, _ => throw new InvalidOperationException("Recruitment must not draw before considering eligible targets."));
        var before = h.Engine.Snapshot;
        var report = h.Run(AiWork.RecruitEnemy, attempts);
        Assert.Equal(AiWorkEnd.AttemptsExhausted, report.End);
        Assert.Equal(AiWorkOutcome.EmptyPlan, report.Outcome);
        Assert.Equal(attempts, report.EmptyPlans);
        Assert.Equal(attempts, report.Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void SearchUsesGlobalPresenceThenLocalAdviceAndCanMissWithoutAnAdviser()
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 3 } : f).ToArray(),
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 3, Y = 3 }).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State with { SettlementId = 3, Acted = true } } :
                o.State.Id == 3 ? o with { State = o.State with { Status = OfficerStatus.Strategist,
                BaseAbilities = new(50, 115, 70, 50) } } : o).Concat(Enumerable.Range(100, 4).Select(id => new OfficerInitialState($"officer.{id}",
                    new(id, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Undiscovered }))).ToArray()
        };
        var h = new Harness(content);
        var before = h.Engine.Snapshot;
        Assert.Equal(1, h.Run(AiWork.Search, 2).Submitted);
        Assert.Equal(3, Assert.IsType<SearchCommand>(Assert.Single(h.Commands)).DestinationId);
        Assert.All(h.Engine.Snapshot.Officers.Where(p => p.Status == OfficerStatus.Undiscovered), p =>
            Assert.Equal(before.Officers.Single(o => o.Id == p.Id), p));
        var unknown = new Harness(content with { Forces = content.Forces.Select(f => f with { AdviserId = null }).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 3 ? o with { State = o.State with { Status = OfficerStatus.Serving } } : o).ToArray() });
        Assert.Equal(1, unknown.Run(AiWork.Search, 1).Submitted);
        Assert.Equal(1, Assert.IsType<SearchCommand>(Assert.Single(unknown.Commands)).DestinationId);
        var empty = new Harness(content with { Officers = content.Officers.Where(o => o.State.Status != OfficerStatus.Undiscovered).ToArray() });
        Assert.Equal(0, empty.Run(AiWork.Search).Submitted);
    }

    [Theory]
    [InlineData(255, true)]
    [InlineData(256, false)]
    public void SearchChecksJourneyLimitForTheChosenDestination(int days, bool reachable)
    {
        var content = Fixture();
        content = content with { Forces = content.Forces.Select(f => f with { AdviserId = null }).ToArray(),
            Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 3, X = 1 + days * 6, Y = 1 }],
            Officers = [.. content.Officers, new("far", new(100, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Undiscovered }),
                new("resident", new(101, 1, 3, new(20, 20, 20, 20), true) { Status = OfficerStatus.Serving })] };
        var h = new Harness(content);
        Assert.Equal(days, h.Engine.GetPersonnelJourney(1, 2, 3, PersonnelJourneyKind.Search, includeAdvice: false).DistanceDays);
        Assert.Equal(reachable ? 2 : 1, h.Run(AiWork.Search, 2).Submitted);
        Assert.Equal(reachable, h.Commands.Cast<SearchCommand>().Any(c => c.DestinationId == 3));
    }

    [Theory]
    [InlineData(true, 1, true)]
    [InlineData(true, 10, false)]
    [InlineData(false, 1, true)]
    [InlineData(false, 10, false)]
    public void SearchUsesBuiltPlaceCorpsOrUnbuiltRegionsCity(bool built, int governingCorps, bool expected)
    {
        var content = Fixture();
        // The built port and its city belong to different corps, so a fallback to the city is observable.
        int cityCorps = built ? (governingCorps == 1 ? 10 : 1) : governingCorps;
        var city = content.Settlements[0] with { Id = 3, CorpsId = cityCorps, X = 3 };
        var port = city with { Id = 4, CorpsId = governingCorps, Kind = SettlementKind.Facility, X = 4 };
        var hidden = new OfficerInitialState("hidden", new(100, null, built ? 4 : null, new(50, 50, 50, 50), false)
            { Status = OfficerStatus.Undiscovered, RegionId = built ? null : 4 });
        content = content with
        {
            Information = content.Information with { Corps = [.. content.Information.Corps, new(10, 1, 2, new(1000, 5000))] },
            Settlements = built ? [.. content.Settlements, city, port] : [.. content.Settlements, city],
            RegionCityIds = new(content.RegionCityIds) { [3] = 3, [4] = 3 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "city", [4] = "port-region" },
            UnbuiltPlaces = built ? [] : [new(4, port.Position)],
            Officers = [.. content.Officers, hidden, new("resident", new(101, 1, built ? 4 : 3, new(20, 20, 20, 20), true)
                { Status = OfficerStatus.Serving })]
        };
        var h = new Harness(content);
        Assert.Contains(4, h.Engine.GetSearchPlaces(1));
        h.Run(AiWork.Search);
        Assert.Equal(expected, h.Commands.Cast<SearchCommand>().Any(c => c.DestinationId == 4));
    }

    [Fact]
    public void SearchDoesNotSelectTreasureOnlyPlacesOrAlreadyDiscoveredPeople()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with
            {
                Treasures = [new(901, "buried", 0, 10, null)],
                TreasureStates = [new(901, new RegionTreasurePlacement(1))]
            },
            Officers = content.Officers.Append(new OfficerInitialState("free", new(100, null, 1,
                new(50, 50, 50, 50), false) { Status = OfficerStatus.Free })).ToArray()
        };
        var h = new Harness(content);
        Assert.Equal(0, h.Run(AiWork.Search).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(0, 60, 41, 89, 2)]
    [InlineData(0, 59, 41, 89, 0)]
    [InlineData(0, 39, 41, 89, 1)]
    [InlineData(0, 40, 41, 89, 0)]
    [InlineData(0, 39, 40, 89, 0)]
    [InlineData(0, 39, 41, 90, 0)]
    [InlineData(1, 9, 0, 115, 1)]
    [InlineData(1, 10, 41, 89, 0)]
    public void PrisonerClassificationPreservesStrictThresholdsAndCurrentAbilityProtection(int threshold, int relation, int affinity, int maximum, int expected)
    {
        Assert.Equal((PrisonerDisposition)expected, PersonnelPlanner.Disposition(threshold, relation, affinity, new(maximum, 1, 1, 1)));
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void CpuPrisonerExecutionUsesReducedProbabilityAndExhaustedDrawsProduceOneEmptyAttempt(int roll, bool execute)
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Relations = [new(1, 2, 0)] },
            Officers = content.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State with { Status = OfficerStatus.Captive, SettlementId = 1 } } : o).ToArray()
        };
        var h = new Harness(content, _ => roll);
        var progress = h.Personnel.PreparePrisoners();
        Assert.Equal(new[] { 5 }, progress.Execute);
        progress = h.Personnel.Dispose(progress, 2);
        Assert.Equal(1, progress.Attempts);
        Assert.Equal(execute ? 0 : 1, progress.EmptyPlans);
        Assert.Equal(execute ? 1 : 0, progress.Submitted);
        Assert.Empty(progress.Execute);
        Assert.Equal(execute ? OfficerStatus.Dead : OfficerStatus.Captive, h.Engine.Snapshot.Officers.Single(p => p.Id == 5).Status);
    }

    private static (Harness Harness, ScenarioInitialState Content) Escort(int loyalty)
    {
        var basis = Military.MilitaryScenario.Create(3);
        var captive = new OfficerState(101, null, 1, new(50, 50, 50, 50), false)
            { Status = OfficerStatus.Captive, ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(1, 0) };
        var content = basis with { Officers = [.. basis.Officers, new("escort", captive.WithLoyalty(1, loyalty)), new("received", captive with { Id = 102 })] };
        var h = new Harness(content, change: world => world with
        {
            Officers = world.Officers.Select(p => p.Id is 2 or 101 ? p with { SettlementId = null, UnitId = 901 } : p).ToArray(),
            Units = [new(901, 1, new(17, 7), 1000)
            {
                FormationId = 400, CommanderId = 2, CorpsId = 1, ServicePlaceId = 1,
                Order = new(MilitaryOrderKind.Return, null, 1),
                MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
            }],
            Simulation = world.Simulation with { NextUnitId = 902 }
        });
        return (h, content);
    }

    [Fact]
    public void LocalRecruitmentAndPlayerMenuIncludeEscortedPrisonersAtTheServicePost()
    {
        var (h, content) = Escort(255);
        var view = new San9.Application.Presentation.StrategySnapshot(content, h.Engine.Snapshot);
        var menu = new San9.Application.Presentation.MapCommandAvailability(view);
        var home = view.World.Settlements.Single(s => s.Id == 1);
        Assert.Contains(101, menu.PersonnelTargets(home, "employ"));
        Assert.DoesNotContain(menu.AppointmentPeople("exile"), p => p.Id == 101);
        Assert.Equal(1, h.Run(AiWork.RecruitLocal, 1).Submitted);
        Assert.Equal(101, Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands)).TargetOfficerId);
        var journey = Assert.Single(h.Engine.Snapshot.Simulation.Tasks).Journey!;
        Assert.Equal(home.Id, journey.DestinationPlaceId);
        Assert.False(journey.Route.FieldDestination);
        Assert.Null(journey.RecruitmentUnitId);
    }

    [Fact]
    public void EscortPrisonerCannotTakeTheLastDisposalAttemptEvenFromAPreparedList()
    {
        var (h, _) = Escort(0);
        var prepared = h.Personnel.PreparePrisoners();
        Assert.Equal(102, Assert.Single(prepared.Release));
        var result = h.Personnel.Dispose(prepared with { Release = [101, 102] }, 1);
        Assert.Equal(1, result.Submitted);
        Assert.Equal(OfficerStatus.Captive, h.Engine.Snapshot.Officers.Single(p => p.Id == 101).Status);
        Assert.Equal(OfficerStatus.Free, h.Engine.Snapshot.Officers.Single(p => p.Id == 102).Status);
    }

    [Theory]
    [InlineData(49, true)]
    [InlineData(50, false)]
    public void UnaffiliatedPrisonerUsesDefaultRelationAndPublicExileCommand(int roll, bool release)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Append(new OfficerInitialState("prisoner", new(900, null, 1,
            new(50, 50, 50, 50), false) { Status = OfficerStatus.Captive, ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(1, 0) })).ToArray() };
        var h = new Harness(content, _ => roll);
        var progress = h.Personnel.PreparePrisoners();
        Assert.Equal(new[] { 900 }, progress.Release);
        progress = h.Personnel.Dispose(progress, 2);
        Assert.Equal(release ? 1 : 0, progress.Submitted);
        if (release) Assert.IsType<ExileOfficerCommand>(Assert.Single(h.Commands));
        Assert.Equal(release ? OfficerStatus.Free : OfficerStatus.Captive, h.Engine.Snapshot.Officers.Single(p => p.Id == 900).Status);
    }

    [Fact]
    public void QuotasCountServingOccupiedPersonnelExcludeCaptivesAndUseWideArithmetic()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = [content.Settlements[0] with { Soldiers = 100, DraftPopulation = 100, Wounded = 50, MerchantPresenceChance = 100 }, content.Settlements[1]],
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State with { Acted = true } } : o)
                .Append(new("prisoner", new(900, 2, 1, new(100, 100, 100, 100), false) { Status = OfficerStatus.Captive })).ToArray()
        };
        var h = new Harness(content);
        var geography = new StrategicGeography(content, null, h.Engine.Snapshot);
        Assert.Equal(3, Staffing.Quotas(h.Engine.Snapshot, 1, geography)[1]);
        Assert.Equal(3, Staffing.ResidentCounts(h.Engine.Snapshot)[1]);
        Assert.Equal(1000, Staffing.Demand(1000, uint.MaxValue, uint.MaxValue, uint.MaxValue,
            (long)uint.MaxValue * 2 + uint.MaxValue / 2, 2));
        Assert.Equal(2, Staffing.Demand(0, 0, 0, 0, 0, 2));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void MoveOfficersKeepsAResidentInACapturedOutpostAndCountsOneInTransit(bool resident, int moves)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[0] with
            {
                Id = 3, Kind = SettlementKind.Facility, X = 3, Y = 3, MerchantPresenceChance = 0, Icons = []
            }],
            Officers = basis.Officers.Select(o => resident && o.State.Id == 2 ?
                o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [3] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "outpost" }
        };
        var h = new Harness(content);
        var quotas = new Dictionary<int, long> { [1] = resident ? 3 : 1, [3] = 0 };
        var state = h.State.WithCampaigns(1, [new(1, 1, 3, 2, 3, 3, CampaignPhase.Securing,
            null, h.Engine.Snapshot.Clock.DayNumber)]);
        Assert.Equal(moves, h.Run(AiWork.MoveOfficers, 1, quotas, state).Submitted);
        if (resident) return;
        var command = Assert.IsType<MoveOfficersCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.DestinationId);
        Assert.Single(command.OfficerIds);
        Assert.Contains(h.Engine.Snapshot.Simulation.Tasks, t => t.Journey?.DestinationPlaceId == 3);
        Assert.Equal(0, h.Run(AiWork.MoveOfficers, 1, quotas, state).Submitted);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void RoutineTransferComparesRulerCapacityAgainstTheAppointedOfficer(bool frontier, int actor)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 3, X = 3, Y = 3 }],
            CityConnections = frontier ? [new(3, 2)] : [],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "region.3" },
            Information = basis.Information with { Offices = [new(901, "office.a", 15000, 10)] }
        };
        var h = new Harness(content, change: w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 2 ? p with { OfficeId = 901 }
                : p.Id == 3 ? p with { Acted = true } : p).ToArray()
        });
        Assert.Equal(1, h.Run(AiWork.MoveOfficers, 1, new Dictionary<int, long> { [1] = 2, [3] = 1 }).Submitted);
        Assert.Equal(actor, Assert.Single(Assert.IsType<MoveOfficersCommand>(Assert.Single(h.Commands)).OfficerIds));
    }

    [Fact]
    public void MovementConsumesOnlySelectedSourceAndCurrentDestinationThenPublishesJourneys()
    {
        var content = Fixture();
        var city = content.Settlements[0];
        content = content with
        {
            Settlements = content.Settlements.Concat(Enumerable.Range(3, 4).Select(id => city with { Id = id, X = id, Y = id })).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State with { SettlementId = 3 } } : o)
                .Append(new("extra", content.Officers[1].State with { Id = 900, SettlementId = 4 })).ToArray()
        };
        var h = new Harness(content);
        var quotas = new Dictionary<int, long> { [1] = 1, [3] = 1, [4] = 0, [5] = 1, [6] = 1 };
        Assert.Equal(2, h.Run(AiWork.MoveOfficers, 5, quotas).Submitted);
        var moves = h.Commands.Cast<MoveOfficersCommand>().ToArray();
        Assert.Equal(new[] { 5, 6 }, moves.Select(m => m.DestinationId));
        Assert.Equal(2, moves.SelectMany(m => m.OfficerIds).Distinct().Count());
        Assert.Equal(1, Staffing.ResidentCounts(h.Engine.Snapshot)[3]);
        Assert.DoesNotContain(4, Staffing.ResidentCounts(h.Engine.Snapshot).Keys);
        Assert.All(h.Engine.Snapshot.Simulation.Tasks, t => Assert.Equal("personnel-move", t.Kind));
    }

    [Fact]
    public void EmptyCitiesBorrowWithoutSurplusButNeverEmptyTheSource()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Concat(Enumerable.Range(3, 3)
                .Select(id => content.Settlements[0] with { Id = id, X = id, Y = id })).ToArray()
        };
        var h = new Harness(content);
        var quotas = new Dictionary<int, long> { [1] = 3, [3] = 1, [4] = 1, [5] = 1 };
        var report = h.Run(AiWork.MoveOfficers, 255, quotas);
        Assert.Equal(2, report.Submitted);
        Assert.Equal(1, report.EmptyPlans);
        var moves = h.Commands.Cast<MoveOfficersCommand>().ToArray();
        Assert.Equal(new[] { 3, 4 }, moves.Select(m => m.DestinationId));
        Assert.All(moves, m => Assert.Single(m.OfficerIds));
        Assert.Equal(2, moves.SelectMany(m => m.OfficerIds).Distinct().Count());
        Assert.Equal(1, Staffing.ResidentCounts(h.Engine.Snapshot)[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmergencyMovementSkipsUnavailableSurplusAndDoesNotSkipNextDestination(bool reject)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Concat(Enumerable.Range(3, 3)
                .Select(id => content.Settlements[0] with { Id = id, X = id, Y = id })).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Acted = true } } :
                o.State.Id is 2 or 3 ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray()
        };
        var h = new Harness(content, reject: reject);
        var quotas = new Dictionary<int, long> { [1] = 0, [3] = 2, [4] = 1, [5] = 1 };
        var report = h.Run(AiWork.MoveOfficers, 255, quotas);
        var moves = h.Commands.Cast<MoveOfficersCommand>().ToArray();
        Assert.Equal(reject ? 2 : 1, moves.Length);
        Assert.Equal(4, moves[0].DestinationId);
        Assert.All(moves, m => Assert.Single(m.OfficerIds));
        if (reject)
        {
            Assert.Equal(5, moves[1].DestinationId);
            Assert.Equal(2, report.Rejected);
            Assert.Equal(2, Staffing.ResidentCounts(h.Engine.Snapshot)[3]);
        }
        else
        {
            Assert.Equal(1, report.EmptyPlans);
            Assert.Equal(1, Staffing.ResidentCounts(h.Engine.Snapshot)[3]);
        }
    }

    [Fact]
    public void RecruitmentForecastIsPureAndUsesTheResolutionThreshold()
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id == 5 ?
            o with { State = o.State.WithLoyalty(2, 20) } : o).ToArray() };
        var h = new Harness(content);
        var before = h.Engine.Snapshot;
        int threshold = h.Engine.GetRecruitmentThreshold(2, 5);
        Assert.Equal(threshold, h.Engine.GetRecruitmentThreshold(2, 5));
        StateAssert.Equal(before, h.Engine.Snapshot);
        Assert.Equal(1, h.Run(AiWork.RecruitEnemy, 1).Submitted);
        h.Engine.EndControl(new("player"));
        h.Engine.EndControl(new("ai:2"));
        var result = h.Engine.AdvanceXun();
        var resolved = Assert.Single(result.Events.OfType<RecruitmentResolvedEvent>());
        Assert.Equal(threshold, resolved.Threshold);
        Assert.Equal(5, resolved.TargetOfficerId);
    }

    private static ScenarioInitialState OrganizationFixture()
    {
        var content = Fixture();
        var settlements = content.Settlements.Concat(Enumerable.Range(3, 7).Select(id => content.Settlements[0] with
            { Id = id, X = id, Y = id, Soldiers = 0, DraftPopulation = 0 })).ToArray();
        return content with
        {
            Settlements = settlements.Select(s => s with { Soldiers = 0, DraftPopulation = 0, Morale = 0 }).ToArray(),
            CityProvinceIds = settlements.ToDictionary(s => s.Id, s => s.Id is 6 or 7 ? 1 : s.Id is 8 or 9 ? 2 : 0),
            ProvinceNameKeys = new() { [0] = "province.0", [1] = "province.1", [2] = "province.2" },
            RegionCityIds = settlements.ToDictionary(s => s.Id, s => s.Id),
            RegionNameKeys = settlements.ToDictionary(s => s.Id, s => $"region.{s.Id}"),
            CityConnections = [new(6, 2), new(8, 2)],
            Officers = content.Officers.Concat(Enumerable.Range(3, 7).Select(id => new OfficerInitialState($"officer.{100 + id}",
                content.Officers[1].State with { Id = 100 + id, SettlementId = id, IsCommander = true }))).ToArray()
        };
    }

    [Fact]
    public void OrganizationCreatesMultipleRegionsWithCurrentResourceSharesAndChosenGovernors()
    {
        var content = OrganizationFixture();
        var h = new Harness(content);
        bool Submit(GameCommand command)
        {
            h.Commands.Add(command);
            var result = h.Engine.Execute(new("player"), command);
            Assert.True(result.Submission.Accepted, result.Submission.Rejection.ToString());
            return true;
        }
        var before = h.Engine.Snapshot;
        var report = Staffing.Organize(h.Engine, content, 1, new(content, null, before), Submit);
        Assert.Equal(2, report.Submitted);
        var children = h.Engine.Snapshot.Corps.Where(c => c.OwnerId == 1 && !c.IsRoot).ToArray();
        Assert.Equal(new int?[] { 106, 108 }, children.Select(c => c.LeaderId));
        Assert.Equal(new uint[] { 12500, 9375 }, children.Select(c => c.Treasury.Food));
        Assert.Equal(new uint[] { 2000, 1600 }, children.Select(c => c.Treasury.Money));
        Assert.Equal(10000UL, h.Engine.Snapshot.Corps.Where(c => c.OwnerId == 1).Aggregate(0UL, (sum, c) => sum + c.Treasury.Money));
        Assert.Equal(50000UL, h.Engine.Snapshot.Corps.Where(c => c.OwnerId == 1).Aggregate(0UL, (sum, c) => sum + c.Treasury.Food));
        Assert.All(h.Commands, c => Assert.Null(Assert.IsType<CreateCorpsCommand>(c).GovernorId));
    }

    [Fact]
    public void ProductionAppendsNewCorpsAndRecomputesRootQuotasBeforeSameXunMovementAndReplays()
    {
        var content = OrganizationFixture();
        var initial = new Harness(content).Engine.Snapshot;
        var session = GameSession.Restore(content, new(initial, [], [], 0) { ScenarioId = content.ScenarioId, Ai = AiState.Create(content) }, GameSession.EngineFactory(content));
        // Explicitly delegate the root: descendants created by its public command must get a turn too.
        session.ConfigureCompanion(new() { AllowDelegatedCorpsOrders = true, PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        var result = session.Apply(session.Request(new EndControlOperation(), "player"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(2, result.Events.OfType<CorpsCreatedEvent>().Count());
        var children = session.Snapshot.Corps.Where(c => c.OwnerId == 1 && !c.IsRoot).ToArray();
        Assert.Equal(2, children.Length);
        foreach (var child in children)
        {
            Assert.Contains(session.LastAiWork, r => r.CorpsId == child.Id && r.Work == AiWork.MoveOfficers);
            Assert.Contains(session.Ai.Corps, c => c.CorpsId == child.Id);
        }
        Assert.Null(session.Ai.Continuation);
        Assert.DoesNotContain(result.Events.OfType<TaskStartedEvent>(), e => e.Task.ForceId == 1 && e.Task.ControllerId == "corps:1" &&
            children.Any(c => session.Snapshot.Settlements.Any(s => s.Id == e.Task.Journey?.DestinationPlaceId && s.CorpsId == c.Id)));
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        StateAssert.Equal(session.Capture(), restored.Capture());
    }

    [Fact]
    public void DissolvedQueuedCorpsAreRemovedAndRootSeesTheirTerritoryInTheSamePass()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 3, Y = 3, CorpsId = 10 }).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State with { Status = OfficerStatus.Governor, SettlementId = 3 } } : o).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Append(new(10, 1, 2, new(1000, 2000))
                { }).ToArray() }
        };
        var initial = new Harness(content).Engine.Snapshot;
        var session = GameSession.Restore(content, new(initial, [], [], 0) { ScenarioId = content.ScenarioId, Ai = AiState.Create(content),
            PlayerForceController = ControllerKind.Player }, GameSession.EngineFactory(content));
        session.ConfigureCompanion(new() { PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        var result = session.Apply(session.Request(new EndControlOperation(), "player"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Single(result.Events.OfType<CorpsDissolvedEvent>());
        Assert.DoesNotContain(session.Snapshot.Corps, c => c.Id == 10);
        Assert.DoesNotContain(session.LastAiWork, r => r.CorpsId == 10);
        Assert.Equal(1, session.Snapshot.Settlements.Single(s => s.Id == 3).CorpsId);
        Assert.Contains(session.LastAiWork, r => r.CorpsId == 1 && r.Work == AiWork.MoveOfficers);
    }

    [Fact]
    public void AutomaticExecutionPausesForPlayerSuccessionAndResumesTheRemainingWorkExactlyOnce()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Relations = [new(1, 2, 0)] },
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Status = OfficerStatus.Captive, SettlementId = 2 } } : o).ToArray(),
            AiPolicy = content.AiPolicy with { WorkRules = content.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key,
                p => p.Value with { OpeningWaitDays = p.Key == AiWork.DisposePrisoner ? 0 : 100000 }) }
        };
        var initial = new Harness(content).Engine.Snapshot;
        const ulong runSeed = 9210881921195698695UL;
        var stream = new StableRandom(StableRandom.DeriveSeed(runSeed, "original-ai:2:68040"));
        Assert.Equal(0UL, stream.NextUInt64() % 100);
        initial = initial with { Simulation = initial.Simulation with { RunSeed = runSeed } };
        var session = GameSession.Restore(content, new(initial, [], [], 0) { ScenarioId = content.ScenarioId, Ai = AiState.Create(content) }, GameSession.EngineFactory(content));
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(new EndControlOperation(), "player")).Disposition);
        var result = session.Apply(session.Request(new EndControlOperation(), "ai:2"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(SimulationBoundary.AwaitingDecision, session.Snapshot.Simulation.Boundary);
        var cursor = Assert.IsType<AiContinuation>(session.Ai.Continuation);
        Assert.Equal(1, cursor.Prisoners!.Submitted);
        Assert.Equal(SaveFailure.NotStable, Assert.Throws<SaveException>(() => SaveService.Encode(session)).Failure);
        long sequence = session.Snapshot.Simulation.NextSequence;
        var command = new ChooseExecutionSuccessorCommand(Guid.NewGuid(), 1, sequence, 1, 2);
        var request = session.Request(new CommandOperation(command), "player", command.CommandId);
        result = session.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Null(session.Ai.Continuation);
        Assert.Equal(OfficerStatus.Dead, session.Snapshot.Officers.Single(p => p.Id == 1).Status);
        Assert.Equal(2, session.Snapshot.Forces.Single(f => f.Id == 1).LeaderId);
        Assert.Single(result.Events.OfType<ControlEndedEvent>());
        Assert.DoesNotContain(result.Events, e => e is StageCompletedEvent);
        Assert.DoesNotContain(session.LastAiWork, r => r.Work == AiWork.Offices);
        Assert.Contains(session.LastAiWork, r => r.Work == AiWork.GrantTreasure);
        Assert.Equal(1, session.LastAiWork.Single(r => r.Work == AiWork.DisposePrisoner).Submitted);
        Assert.Equal(SessionDisposition.AlreadyProcessed, session.Apply(request).Disposition);
    }

    [Fact]
    public void DelegatedChildPersonnelCannotUseDirectRootPeopleOrTreasury()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Concat(new[] { 3, 4 }.Select(id => content.Settlements[0] with { Id = id, X = id, Y = id, CorpsId = 10 })).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State.WithLoyalty(1, 70) with
                { SettlementId = 3, Status = o.State.Id == 2 ? OfficerStatus.Governor : OfficerStatus.Serving } } : o).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Append(new(10, 1, 2, new(5000, 3000))
                { }).ToArray() }
        };
        var initial = new Harness(content).Engine.Snapshot;
        var session = GameSession.Restore(content, new(initial, [], [], 0) { ScenarioId = content.ScenarioId, Ai = AiState.Create(content) }, GameSession.EngineFactory(content));
        var root = session.Snapshot.Corps.Single(c => c.Id == 1);
        var result = session.Apply(session.Request(new EndControlOperation(), "player"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(root.Treasury, session.Snapshot.Corps.Single(c => c.Id == 1).Treasury);
        Assert.False(session.Snapshot.Officers.Single(p => p.Id == 1).Acted);
        Assert.All(session.LastAiWork, r => Assert.Equal(10, r.CorpsId));
        Assert.DoesNotContain(result.Events.OfType<ResourceChangedEvent>(), e => e.Account == new ResourceAccount(ResourceOwnerKind.Corps, 1));
        Assert.All(result.Events.OfType<TaskStartedEvent>(), e => Assert.Contains(e.Task.OfficerId, new[] { 2, 3 }));
    }

    [Fact]
    public void FailedAdvanceRollsBackCreatedCorpsPersonnelStrategyAndCommandIdentity()
    {
        var content = OrganizationFixture();
        var rules = new FailAfterOrganization
        {
            Personnel = new(content.Settlements.Select(s => new PersonPlace(s.Id, s.Position)), content.RegionCityIds,
                content.CityConnections, content.CityProvinceIds)
        };
        var session = GameSession.Start(content, 190, world => new SimulationEngine(world, rules), playerForceController: ControllerKind.Automatic);
        session.ConfigureCompanion(new() { ComputerCorpsOptions = new() { AutomaticOrganization = true } });
        var before = session.Capture();
        var request = session.Request(new AdvanceOperation());
        Assert.Throws<InvalidOperationException>(() => session.Apply(request));
        Assert.True(rules.SawCreatedCorps);
        StateAssert.Equal(before, session.Capture());
        Assert.Empty(session.LastAiWork);
        Assert.Equal(request.Sequence, session.Request(new AdvanceOperation()).Sequence);
    }

    private sealed class FailAfterOrganization : SimulationRules
    {
        internal bool SawCreatedCorps { get; private set; }
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events)
        {
            if (stage != ResolutionStage.BeforeDailyCommands) return;
            SawCreatedCorps = world.Corps.Count > 2;
            throw new InvalidOperationException("Injected failure after personnel and organization work.");
        }
    }
}
