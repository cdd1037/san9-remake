using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class SearchRecruitmentPresentationTests
{
    private static ScenarioInitialState Discovery()
    {
        var basis = CommunitySearchSessionTests.Definition("volunteers");
        return basis with
        {
            SearchEvents = [],
            Officers = [.. basis.Officers.Select(p => p.State.Id == 2
                ? p with { State = p.State with { BaseAbilities = new(50, 50, 500, 50) } } : p),
                new("hidden", new(3, null, 1, new(80, 70, 60, 90), false)
                { Status = OfficerStatus.Undiscovered, Injury = 2 })]
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FullAutomationUsesEventSettingAndLeavesDecisionsToPlayer(bool skip)
    {
        var definition = Discovery() with { SearchEvents = CommunitySearchSessionTests.Definition("volunteers").SearchEvents };
        var session = GameSession.Start(definition, 190, companionSettings: new()
            { PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        Assert.True(session.Execute(new(CorpsControl.ControllerId(1)),
            new SearchCommand(Guid.NewGuid(), 1, 0, [2], 1)).Submission.Accepted);
        session.ConfigureCompanion(new() { SkipAutoSearchEvents = skip });
        session.AdvanceXun();
        Assert.Equal("player", session.GetPendingResponse()?.Owner.ControllerId);
        if (skip) Assert.Equal(3, session.GetSearchRecruitmentPrompt()?.DiscoveredOfficerId);
        else Assert.Equal("volunteers", session.GetCommunitySearchPrompt()?.EventId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChildSearchKeepsItsIssuerForReportsAndRecruitment(bool manual)
    {
        var basis = Discovery();
        var definition = basis with
        {
            Settlements = [basis.Settlements[0] with { CorpsId = 7 }, basis.Settlements[0] with { Id = 2, CorpsId = 1 }],
            Information = basis.Information with { Corps = [..basis.Information.Corps,
                new(7, 1, 2, new(1000, 1000)) { Delegation = new GeneralDelegation() }] },
            Officers = [basis.Officers[0] with { State = basis.Officers[0].State with { SettlementId = 2 } }, ..basis.Officers.Skip(1)]
        };
        var session = GameSession.Start(definition, 190, companionSettings: new() { AllowDelegatedCorpsOrders = manual });
        string issuer = manual ? "player" : CorpsControl.ControllerId(7);
        Assert.True(session.Execute(new(issuer), new SearchCommand(Guid.NewGuid(), 1, 0, [2], 1)).Submission.Accepted);
        var save = SaveService.Encode(session);
        CheckResolution(SaveService.Decode(save, definition), manual, false);
        CheckResolution(SaveService.Decode(save, definition), manual, true);
    }

    private static void CheckResolution(GameSession session, bool manual, bool interventionAtResolution)
    {
        session.ConfigureCompanion(new() { AllowDelegatedCorpsOrders = interventionAtResolution });

        var texts = new TextCatalog(TextCatalog.CurrentSchemaVersion, [])
            { Messages = new() { ["search-money"] = new([new MessageLiteral("funds")]) } };
        var report = PersonnelPresentation.Results(session.View, session.Messages(texts), texts,
            new(new() { ["search-money"] = new("search-money", []) }),
            [new SearchResolvedEvent(session.Snapshot.Clock, 2, 1, null, false) { Result = SearchResultKind.Money }], _ => 0);
        Assert.Equal(manual ? 1 : 0, report.Count);

        var result = session.AdvanceXun();
        if (manual)
        {
            Assert.Equal("player", session.GetPendingResponse()?.Owner.ControllerId);
            Assert.Equal(3, session.GetSearchRecruitmentPrompt()?.DiscoveredOfficerId);
        }
        else
        {
            Assert.Null(session.GetPendingResponse());
            Assert.Contains(result.Events, e => e is SearchResolvedEvent { Result: SearchResultKind.Person });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingDiscoveryProvidesDecisionPersonWithoutRevealingCatalogEntry(bool accept)
    {
        var session = GameSession.Start(Discovery(), 190);
        Assert.True(session.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [2], 1)).Submission.Accepted);
        session.AdvanceXun();
        Assert.Equal(3, session.GetSearchRecruitmentPrompt()!.DiscoveredOfficerId);
        var before = session.Snapshot;
        var texts = new TextCatalog(TextCatalog.CurrentSchemaVersion, [])
        { Messages = new() { ["prompt"] = new([new MessageLiteral("选择")]) } };
        var presentation = CommandPresentation.Empty with
        {
            Decisions = new(new()
            {
                ["search-recruitment"] = new(DecisionWindowKind.PersonDisposition, new("prompt", []), [], [],
                    new() { ["accept"] = "登用", ["decline"] = "静观" })
            }, [])
        };

        var draft = DecisionDraft.Read(session, texts, presentation)!;
        var person = Assert.IsType<DecisionPerson>(draft.SubjectPerson);
        Assert.Equal(3, person.Id);
        Assert.Equal("hidden", person.NameKey);
        Assert.Equal(1, session.Snapshot.Officers.Single(o => o.Id == person.Id).Injury);
        Assert.Equal(new OfficerAbilities(72, 63, 54, 81), person.Abilities);
        Assert.DoesNotContain(draft.Before.Officers, o => o.Id == person.Id);
        Assert.Equal(OfficerStatus.Undiscovered, session.Snapshot.Officers.Single(o => o.Id == person.Id).Status);
        Assert.Same(before, session.Snapshot);

        var answer = draft.Options.Single(o => o.Role == (accept ? "accept" : "decline"))
            .CreateCommand(Guid.NewGuid(), session.Snapshot.Simulation.NextSequence, null, 0);
        var result = session.Execute(new(draft.ControllerId), answer);
        Assert.True(result.Submission.Accepted);
        Assert.Single(result.Events.OfType<SearchResolvedEvent>());
        Assert.Null(session.GetSearchRecruitmentPrompt());
        Assert.NotEqual(SimulationBoundary.AwaitingDecision, session.Snapshot.Simulation.Boundary);
        Assert.Contains(session.View.Officers, o => o.Id == person.Id);
    }
}
