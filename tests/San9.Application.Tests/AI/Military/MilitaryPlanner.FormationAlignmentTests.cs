using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class AssaultMilitaryPlannerTests : MilitaryPlannerFixture
{
    private static ScenarioInitialState WithFormationRequest(ScenarioInitialState content, AiWork work) =>
        work != AiWork.FulfillRequest ? content : content with
        {
            Forces = content.Forces.Append(new(3, "requester", 3, 50) { LeaderId = 101 }).ToArray(),
            Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 3, OwnerId = 3, X = 17 }],
            Officers = [.. content.Officers, new("requester", new(101, 3, 3, new(30, 30, 30, 30), false) { Status = OfficerStatus.Ruler })],
            RegionCityIds = new(content.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "requester" },
            Information = content.Information with
                { Corps = content.Information.Corps.Append(new(3, 3, 101, new(1000, 1000)) { IsRoot = true }).ToArray() },
            Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(87, 7), new(1, 1)) { FacilityTypeId = 701 }) }
        };

    private static WorldSnapshot WithFormationRequest(WorldSnapshot world, AiWork work) =>
        work != AiWork.FulfillRequest ? world : world with
            { Simulation = world.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)] } };

    [Theory]
    [InlineData(AiWork.Attack, 1, 700)]
    [InlineData(AiWork.Attack, 3, 600)]
    [InlineData(AiWork.FulfillRequest, 1, 700)]
    [InlineData(AiWork.FulfillRequest, 3, 600)]
    public void AProtectedFiringPositionCanOutweighHigherGarrisonDamage(AiWork work, int range, int formation)
    {
        var basis = WithNavalFormations(Fixture());
        var map = basis.Military!;
        var field = map.Formations[0] with { Combat = new(10, 10, 10, 10, 10) };
        var content = basis with
        {
            Military = map with
            {
                Formations = map.Formations.SetItem(0, field)
                    .Add(field with { Id = 600, Combat = new(10, 24, 10, 10, 10) })
                    .Add(field with { Id = 700, Combat = new(10, 20, 10, 10, 10),
                        Attack = new(3, true) { RangedSiege = true } }),
                Places = map.Places.SetItem(1, map.Places[1] with { Attack = new(range, false), Combat = new(20, 10, 10, 10, 10) })
            },
            AiPolicy = basis.AiPolicy with { Military = basis.AiPolicy.Military with
                { Formations = basis.AiPolicy.Military.Formations.Add(AiFormationRole.SiegeTower, 600)
                    .Add(AiFormationRole.Catapult, 700) } }
        };
        var h = new Harness(WithFormationRequest(content, work), w => WithFormationRequest(w, work) with
        {
            Settlements = w.Settlements.Select(s => s.Id == 2
                ? s with { Soldiers = 12000, Durability = 500, MaxDurability = 500 } : s).ToArray()
        });
        Assert.Equal(1, h.Run(work, 1).Submitted);
        Assert.Equal(formation, h.SingleDeployment().FormationId);
    }

    [Theory]
    [InlineData(AiWork.Attack)]
    [InlineData(AiWork.FulfillRequest)]
    public void RouteObstacleKeepsSiegePriorityOnHarborAttack(AiWork work)
    {
        var content = WithNavalFormations(Fixture(), harbor: true);
        var land = content.Military!.Formations[0];
        content = content with
        {
            Settlements = [.. content.Settlements, content.Settlements[1] with
                { Id = 4, OwnerId = 1, X = 7, Soldiers = 0, Morale = 0 }],
            RegionCityIds = new(content.RegionCityIds) { [4] = 1 },
            RegionNameKeys = new(content.RegionNameKeys) { [4] = "obstacle" },
            Military = content.Military with
            {
                Formations = content.Military.Formations.Add(land with { Id = 600, Combat = new(1, 1, 1, 1, 10) }),
                Facilities = content.Military.Facilities.Add(content.Military.Facilities[1] with { Id = 702 }),
                Places = content.Military.Places.Add(new(4, new(37, 7), new(1, 1)) { FacilityTypeId = 702 }),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 5 ? 1 : i % 20 < 10 ? 4 : 2)).ToImmutableArray()
            },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with
                { RouteObstacleFacilityIds = [702], Formations = content.AiPolicy.Military.Formations.Add(AiFormationRole.Ram, 600) } }
        };
        var h = new Harness(WithFormationRequest(content, work), w => WithFormationRequest(w, work));
        Assert.Equal(1, h.Run(work, 1).Submitted);
        Assert.Equal(600, h.SingleDeployment().FormationId);
    }

    [Theory]
    [InlineData(AiWork.Attack)]
    [InlineData(AiWork.FulfillRequest)]
    public void AFieldFormationCanAssaultWithoutFollowingAnUnusableRangedTactic(AiWork work)
    {
        var content = WithNavalFormations(Fixture());
        var land = content.Military!.Formations[0];
        content = content with
        {
            Officers = content.Officers.Select(p => p with { State = p.State with { LearnedTactics = [7000] } }).ToArray(),
            Military = content.Military with
            {
                Formations = content.Military.Formations.Add(land with { Id = 600, Combat = new(1, 1, 1, 1, 10) }),
                Tactics = [new(7000, 2, TacticEffect.Martial, 20, 1, 0, true, false, [400, 600])]
            },
            AiPolicy = content.AiPolicy with { Military = content.AiPolicy.Military with
                { Formations = content.AiPolicy.Military.Formations.Add(AiFormationRole.Mobile, 600) } }
        };
        var h = new Harness(WithFormationRequest(content, work), w => WithFormationRequest(w, work));
        Assert.Equal(1, h.Run(work, 1).Submitted);
        var command = h.SingleDeployment();
        Assert.Equal(400, command.FormationId);
        Assert.Contains(7000, command.Tactics.Values);
    }
}
