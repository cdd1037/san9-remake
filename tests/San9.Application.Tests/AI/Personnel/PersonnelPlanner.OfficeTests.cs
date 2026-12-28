using San9.Application.AI.Strategy;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Tests.AI.Personnel;

public sealed partial class PersonnelPlannerTests
{
    [Theory]
    [InlineData(false, 10000, 1000, 902, 901)]
    [InlineData(false, 10001, 1000, 901, null)]
    [InlineData(true, 0, 1000, 901, null)]
    [InlineData(false, 0, 99, null, 901)]
    public void CivilSpecialistsYieldToCommandNeedsAndMilitaryPayroll(
        bool frontier, uint reserve, uint funds, int? scholar, int? general)
    {
        var basis = Fixture();
        var h = new Harness(basis with
        {
            CityConnections = frontier ? basis.CityConnections : [],
            Information = basis.Information with { Offices = [
                new(901, "office.army", 15000, 10),
                new(902, "office.civil", 10000, 6)
                    { AppointmentGroup = OfficeAppointmentGroup.Civil, AbilityBonuses = new(0, 2, 2, 0) }
            ] },
            Officers = basis.Officers.Select(o => o.State.Id switch
            {
                2 => o with { State = o.State with { BaseAbilities = new(31, 93, 92, 79) } },
                3 => o with { State = o.State with { BaseAbilities = new(80, 60, 55, 75) } },
                _ => o
            }).ToArray()
        }, change: w => w with { Corps = w.Corps.Select(c => c with { Treasury = new(funds, 50000) }).ToArray() });
        var state = reserve == 0 ? h.State : h.State with
        {
            Campaigns = [new(1, 1, 2, 2, 2, 1, CampaignPhase.Gathering, null, 0) { Reserves = [new(1, reserve, 2)] }]
        };
        h.Run(AiWork.Offices, state: state);
        Assert.Equal(scholar, h.Engine.Snapshot.Officers.Single(p => p.Id == 2).OfficeId);
        Assert.Equal(general, h.Engine.Snapshot.Officers.Single(p => p.Id == 3).OfficeId);
        Assert.Equal(0, h.Run(AiWork.Offices, state: state).Submitted);
    }

    [Theory]
    [InlineData(1, 3, 15000, 902)]
    [InlineData(3, 3, 15000, 902)]
    [InlineData(3, 2, 15000, 901)]
    [InlineData(3, 2, 10000, 902)]
    public void PendingDepartureOnlyNeedsItsProjectedCommander(int partner, int incumbent, uint soldiers, int expected)
    {
        var basis = Fixture();
        var h = new Harness(basis with
        {
            CityConnections = [],
            Information = basis.Information with { Offices = [
                new(901, "office.army", 15000, 10),
                new(902, "office.civil", 10000, 6) { AppointmentGroup = OfficeAppointmentGroup.Civil }
            ] },
            Officers = basis.Officers.Select(o => o.State.Id == incumbent
                ? o with { State = o.State with { OfficeId = 901 } } : o).ToArray()
        });
        var state = h.State with
        {
            Campaigns = [new(1, 1, 2, 2, 2, 1, CampaignPhase.Advancing, null, 0)
                { Pending = [new(1, soldiers, [2, partner], 10, 5, null)] }]
        };
        h.Run(AiWork.Offices, state: state);
        Assert.Equal(expected, h.Engine.Snapshot.Officers.Single(p => p.Id == 2).OfficeId);
        Assert.Equal(0, h.Run(AiWork.Offices, state: state).Submitted);
    }

    [Theory]
    [InlineData(99, 901)]
    [InlineData(98, 902)]
    [InlineData(45, 902)]
    [InlineData(44, null)]
    public void PayrollIncludesUntitledStaffAndFallsBackToAffordableOffices(uint funds, int? expected)
    {
        var basis = Fixture();
        var h = new Harness(basis with
        {
            Information = basis.Information with { Offices = [
                new(901, "office.high", 20000, 10) { GovernorPriority = 2 },
                new(902, "office.low", 15000, 4) { GovernorPriority = 1 }
            ] }
        }, change: w => w with { Corps = w.Corps.Select(c => c with { Treasury = new(funds, 50000) }).ToArray() });
        h.Run(AiWork.Offices);
        Assert.Equal(expected, h.Engine.Snapshot.Officers.Single(p => p.Id == 2).OfficeId);
        Assert.Null(h.Engine.Snapshot.Officers.Single(p => p.Id == 3).OfficeId);
        Assert.Equal(funds, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        Assert.Equal(0, h.Run(AiWork.Offices).Submitted);
    }

    [Theory]
    [InlineData(false, 0, 0, 10, true, 2)]
    [InlineData(true, 89, 90, 10, false, 3)]
    [InlineData(true, 90, 89, 10, false, 2)]
    [InlineData(true, 90, 0, 0, true, 3)]
    [InlineData(true, 90, 9, 0, true, 2)]
    public void SameBatchSavingsStayWithThePayingCorps(bool split, uint root, uint branch, int pay, bool occupied, int winner)
    {
        var basis = split ? RewardTimingContent() : Fixture();
        var h = new Harness(basis with
        {
            Information = basis.Information with { Offices = [new(901, "office.army", 15000, pay)] },
            Officers = basis.Officers.Select(o => occupied && o.State.Id == 3
                ? o with { State = o.State with { OfficeId = 901 } } : o).ToArray()
        }, change: w => w with
        {
            Corps = w.Corps.Select(c => c with { Treasury = new(c.Id == 1 ? root : branch, 50000) }).ToArray()
        });
        h.Run(AiWork.Offices);
        Assert.Equal(winner, h.Engine.Snapshot.Officers.Single(p => p.OfficeId == 901).Id);
        Assert.Equal(0, h.Run(AiWork.Offices).Submitted);
    }
}
