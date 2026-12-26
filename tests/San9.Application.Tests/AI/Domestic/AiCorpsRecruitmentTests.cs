using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests.AI.Domestic;

public sealed class AiCorpsRecruitmentTests
{
    private static ScenarioInitialState Fixture(bool domestic = true)
    {
        var basis = G01ScenarioTests.Fixture();
        return basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 3, CorpsId = 3,
                Soldiers = 100, DraftPopulation = 100000, Commerce = 0, Cultivation = 0, PublicOrder = 0 }],
            Officers = basis.Officers.Select(p => p.State.Id is 2 or 3 ? p with { State = p.State with
                { SettlementId = 3, BaseAbilities = new(100, 100, 100, 100) } } : p).ToArray(),
            Information = basis.Information with { Relations = [new(1, 2, 100)], Corps = [.. basis.Information.Corps,
                new(3, 1, 2, new(100000, 1000000)) {
                    Delegation = domestic ? new DomesticDelegation() : new GeneralDelegation() }] },
            CityConnections = [new(3, 2)],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 3 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three" },
            AiPolicy = basis.AiPolicy with { WorkRules = basis.AiPolicy.WorkRules.SetItem(AiWork.Recruit, new(0, 0, 1, true, true)) }
        };
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void OnlyExplicitDomesticDelegationNeedsTheOwningForcesRecruitmentOption(bool player, bool enablePlayer, bool domestic)
    {
        var session = GameSession.Start(Fixture(domestic), 190,
            playerForceController: player ? ControllerKind.Player : ControllerKind.Automatic,
            companionSettings: new()
            {
                ComputerCorpsOptions = new() { DomesticDelegationRecruitment = !enablePlayer },
                PlayerDelegatedCorpsOptions = new() { DomesticDelegationRecruitment = enablePlayer }
            });
        var result = session.Apply(session.Request(new EndControlOperation(), player ? "player" : "ai:1"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        bool recruit = !domestic || player == enablePlayer;
        var reports = session.LastAiWork.Where(r => r.CorpsId == 3).ToArray();
        Assert.Equal(recruit, result.Events.OfType<DevelopmentCompletedEvent>().Any(e =>
            e.Command.SettlementId == 3 && e.Command.Activity == DomesticActivity.Recruit));
        Assert.Equal(recruit, Assert.Single(reports, r => r.Work == AiWork.Recruit).End != AiWorkEnd.Permission);
        Assert.Equal(domestic, Assert.Single(reports, r => r.Work == AiWork.Attack).End == AiWorkEnd.Permission);
        Assert.Equal(domestic, Assert.Single(reports, r => r.Work == AiWork.FulfillRequest).End == AiWorkEnd.Permission);
        Assert.Equal(domestic, Assert.Single(reports, r => r.Work == AiWork.Seize).End == AiWorkEnd.Permission);
        Assert.NotEqual(AiWorkEnd.Permission, Assert.Single(reports, r => r.Work == AiWork.Transport).End);
        if (recruit)
            Assert.True(Array.FindIndex(reports, r => r.Work == AiWork.Recruit) <
                Array.FindIndex(reports, r => r.Work == AiWork.Train));
    }

    [Fact]
    public void ResidualCannotBypassChildCorpsPermissions()
    {
        var basis = Fixture();
        var rules = basis.AiPolicy.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Value with
        {
            Enabled = p.Key is AiWork.Train or AiWork.Search or AiWork.Residual,
            AllowsChildCorps = p.Key == AiWork.Residual
        });
        var content = basis with { AiPolicy = basis.AiPolicy with { WorkRules = rules } };
        var session = GameSession.Start(content, 190);
        session.EndControl(new("player"));
        var residual = Assert.Single(session.LastAiWork, w => w.CorpsId == 3 && w.Work == AiWork.Residual);
        Assert.Equal(AiWorkEnd.Permission, residual.End);
        Assert.Equal(0, residual.Attempts);
    }

    [Fact]
    public void RestoredSessionUsesTheSameExternalRecruitmentOption()
    {
        var content = Fixture();
        var settings = new CompanionSettings { PlayerDelegatedCorpsOptions = new() { DomesticDelegationRecruitment = true } };
        var session = GameSession.Start(content, 190, companionSettings: settings);
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        Assert.Equal(CompanionSettings.Default, restored.Companion);
        restored.ConfigureCompanion(settings);
        var request = session.Request(new EndControlOperation());
        var result = session.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(SessionDisposition.Accepted, restored.Apply(request).Disposition);
        Assert.Contains(result.Events.OfType<DevelopmentCompletedEvent>(), e =>
            e.Command.SettlementId == 3 && e.Command.Activity == DomesticActivity.Recruit);
        StateAssert.Equal(session.Capture(), restored.Capture());
    }
}
