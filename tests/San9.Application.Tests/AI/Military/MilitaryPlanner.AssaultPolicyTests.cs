using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(0, false, AiGroup.Unassigned, 21000u)]
    [InlineData(1, false, AiGroup.Unassigned, 23000u)]
    [InlineData(2, false, AiGroup.Unassigned, 25000u)]
    [InlineData(3, false, AiGroup.Unassigned, 28000u)]
    [InlineData(0, false, AiGroup.Favored, 26000u)]
    [InlineData(3, false, AiGroup.Favored, 33000u)]
    [InlineData(3, true, AiGroup.Favored, 20000u)]
    public void TheStrategicAdvantageMustStrictlyExceedTheDecisionMakersThreshold(
        int personality, bool aggressive, AiGroup group, uint threshold)
    {
        var content = WaveFixture(6, 20000, personality, aggressive);
        Harness With(uint usable) => new(content, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 10000 + usable } : s).ToArray()
        });
        Assert.Equal(0, With(threshold).Run(AiWork.Attack, 1, group).Submitted);
        Assert.Equal(1, With(threshold + 1).Run(AiWork.Attack, 1, group).Submitted);
    }

    private static ScenarioInitialState ThirdPartyFront(uint soldiers)
    {
        var basis = AttackReserveFixture(1000);
        return basis with
        {
            Forces = [.. basis.Forces, basis.Forces[1] with { Id = 3, LeaderId = 101 }],
            Officers = [.. basis.Officers, new("ally", basis.Officers[^1].State with { Id = 101, OwnerId = 3, SettlementId = 3 })],
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = soldiers }
                : s.Id == 3 ? s with { OwnerId = 3 } : s).ToArray(),
            Information = basis.Information with
            {
                Relations = [new(1, 2, 0), new(1, 3, 80)],
                Corps = [.. basis.Information.Corps, new(3, 3, 101, new(1000, 1000)) { IsRoot = true }]
            }
        };
    }

    [Theory]
    [InlineData(false, 2, 0)]
    [InlineData(true, 2, 1)]
    [InlineData(false, 10, 1)]
    [InlineData(false, 10, 0, 20000u, 15000u)] // Our 10000 alone miss the 12000 opening.
    [InlineData(true, 10, 1, 20000u, 15000u)]
    [InlineData(true, 10, 0, 20000u, 15000u, UnitCondition.Confused)]
    public void AThirdArmyCanWinTheRaceButOnlyAPartnerCanHelpTheOpening(bool partner, int speed, int orders,
        uint troops = 40000, uint defenders = 5000, UnitCondition condition = UnitCondition.Normal)
    {
        var basis = ThirdPartyFront(troops);
        var map = basis.Military!;
        // The rival has time to wear down this garrison over multiple turns.
        // A faster march still gets there, and a coalition need not race its partner.
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray(),
            Military = map with { Formations = map.Formations.SetItem(0, map.Formations[0] with { MovementBudget = speed })
                .Add(map.Formations[0] with { Id = 401, Combat = new(10, 1, 1, 10, 10), Attack = new(1, false) }) }
        };
        var h = new Harness(content, w => w with
        {
            Units = [new(900, 3, new(62, 7), 10000)
            {
                ServicePlaceId = 3, FormationId = 401, Morale = 90, HasEnteredDailyCycle = true, Condition = condition,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2)
            }],
            Simulation = w.Simulation with { NextUnitId = 901, Alliance = partner ? new(2, 1, [1, 3], 10) : null }
        });
        Assert.Equal(orders, h.Run(AiWork.Attack, 1).Submitted);
        if (orders > 0) Assert.Equal(2, h.SingleDeployment().Order.SettlementId);
    }

    [Theory]
    [InlineData(25000u, true, true, 0)]
    [InlineData(25001u, true, true, 1)]
    [InlineData(25001u, false, true, 0)]
    [InlineData(25001u, true, false, 0)]
    [InlineData(25001u, false, false, 0)]
    [InlineData(40001u, false, false, 1)]
    public void CoalitionDiscountRequiresARequestForThisFacility(uint soldiers, bool facility, bool requested, int expected)
    {
        var content = ThirdPartyFront(soldiers);
        var h = new Harness(content, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 2 && facility ? s with { Kind = SettlementKind.Facility } : s).ToArray(),
            Simulation = w.Simulation with
            {
                Alliance = new(2, 1, [1, 3], 10),
                AttackRequests = requested ? [new(1, 3, 2, 2, 19)] : []
            }
        });
        Assert.Equal(expected, h.Run(AiWork.Attack, 1, AiGroup.Favored).Submitted);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    public void TemperamentChangesTheNumberOfWholeTeamsWithoutSendingSmallDetachments(int personality, int count)
    {
        var h = new Harness(WaveFixture(9, 15000, personality), w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = 500, MaxDurability = 500 } : s).ToArray(),
            Officers = w.Officers.Select(p => p.OwnerId == 2 ? p with
                { BaseAbilities = p.BaseAbilities with { Leadership = 80 } } : p).ToArray()
        });
        Assert.Equal(count, h.Run(AiWork.Attack).Submitted);
        var teams = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(20000u, teams[0].Soldiers);
        Assert.All(teams.Skip(1), team => Assert.Equal(10000u, team.Soldiers));
    }

    [Theory]
    [InlineData(100, 70, false, 1, 3)]
    [InlineData(0, 70, false, 1, 2)]
    [InlineData(100, 40, false, 1, 2)]
    [InlineData(100, 70, true, 1, 2)]
    [InlineData(100, 70, true, 9, 3)]
    public void ACapableLeaderAccountsForTheGarrisonSiegeEquipmentAndMarch(
        int intelligence, int defender, bool siege, int cost, int expected)
    {
        var basis = siege ? AssaultFixture(0, 10, 15500) : WaveFixture(8, 15500);
        var map = basis.Military!;
        var h = new Harness(basis with { Military = map with { Terrains = map.Terrains.SetItem(0, new(0, cost, null)) } },
            w => w with
            {
                Settlements = w.Settlements.Select(s => s.Id == 2 ? s with { Durability = 500, MaxDurability = 500 } : s).ToArray(),
                Officers = w.Officers.Select(p => p.Id switch
                {
                    1 => p with { Personality = 2, BaseAbilities = new(90, intelligence, 70, 70) },
                    100 => p with { BaseAbilities = p.BaseAbilities with { Leadership = defender } },
                    _ => p
                }).ToArray()
            });
        Assert.Equal(expected, h.Run(AiWork.Attack).Submitted);
    }

    [Theory]
    [InlineData(0, 80, false)]
    [InlineData(0, 31, false)]
    [InlineData(0, 30, false)] // Equal to the adjusted threshold is sufficient to continue.
    [InlineData(0, 25, true)]
    [InlineData(0, 20, true)]
    [InlineData(2, 80, true)]
    [InlineData(3, 80, true)]
    public void TemperamentAndMoraleAffectAnIsolatedColumnsStoppingPoint(int personality, int morale, bool recall)
    {
        var h = new Harness(WaveFixture(4, 20000, personality), w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 2 ? p with { UnitId = 900, SettlementId = null } : p).ToArray(),
            Units = [new(900, 1, new(57, 7), 8000)
            {
                FormationId = 400, CommanderId = 2, CorpsId = 1, ServicePlaceId = 1, Morale = morale,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2), HasEnteredDailyCycle = true,
                MemberPositions = FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(2, BattleRank.Middle))
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(recall ? 1 : 0, h.Run(AiWork.Retreat).Submitted);
    }
}
