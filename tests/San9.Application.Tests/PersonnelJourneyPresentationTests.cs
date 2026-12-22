using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class PersonnelJourneyPresentationTests
{
    private static (TextCatalog Texts, CommandPresentation Content) Presentation(GameSession session)
    {
        string[] roles = ["journey-interrupted", "journey-withdrawal", "journey-interrupted-record", "journey-arrived", "journey-arrived-record"];
        var texts = MissionScenario.Texts(session.View) with
        {
            Messages = roles.ToDictionary(r => r, r => new MessageDefinition(r.StartsWith("journey-arrived", StringComparison.Ordinal)
                ? [new MessageValue(new("binding", "count")), new MessageLiteral(":"), new MessageValue(new("binding", "return-kind"))]
                : r == "journey-interrupted-record"
                    ? [new MessageValue(new("property", "person.name", Arguments: [new("binding", "actor")])),
                        new MessageLiteral("放弃"), new MessageValue(new("binding", "command-name")), new MessageLiteral("了。")]
                    : [new MessageValue(new("binding", "command-name"))]))
        };
        var content = CommandPresentation.Empty with { Personnel = new(roles.ToDictionary(r => r, r => new DecisionMessageDefinition(r,
            r.StartsWith("journey-arrived", StringComparison.Ordinal) ? new() { ["count"] = "count", ["return-kind"] = "return-kind" }
                : new() { ["command-name"] = "command-name", ["actor"] = "actor" }, r == "journey-interrupted" ? "actor" : null))) };
        return (texts, content);
    }

    [Fact]
    public void SuccessfulBatchRecruitmentUsesGenericWithdrawalForOtherEnvoys()
    {
        var definition = G01ScenarioTests.Fixture();
        definition = definition with {
            Officers = [.. definition.Officers.Select(p => p.State.Id is 2 or 3 ? p with {
                State = p.State with { BaseAbilities = new(50,50,500,50) } } : p),
                new("free",new OfficerState(7,null,1,new(50,50,50,50),false) { Status = OfficerStatus.Free }.WithLoyalty(1,100))]
        };
        var session = GameSession.Start(definition,42);
        Assert.True(session.Execute(new("player"),new RecruitOfficersCommand(Guid.NewGuid(),1,0,[3,2],7)).Submission.Accepted);
        var before = session.View;
        var events = session.AdvanceXun().Events;
        var index = Enumerable.Range(0,events.Count).Single(i => events[i] is PersonnelJourneyInterruptedEvent);
        var fact = (PersonnelJourneyInterruptedEvent)events[index];
        Assert.Equal(3,fact.OfficerId);
        var (texts,content) = Presentation(session);
        var output = PersonnelJourneyPresentation.Read(before,session.Messages(texts,before.World),texts,content.Personnel!,events,index,_ => 0, executionMap: true);
        Assert.Equal("journey-interrupted", Assert.Single(output.Messages).Message.Key);
        Assert.Equal(3, output.Messages[0].SpeakerId);
        var record = Assert.Single(output.Records).Message;
        Assert.Equal("journey-interrupted-record", record.Key);
        Assert.EndsWith("放弃登庸了。", record.BbCode);
    }

    [Fact]
    public void ActualTargetReleasePublishesInterruptionBeforeReturnAndOnlyOnceAcrossPlayers()
    {
        var baseline = G01ScenarioTests.Fixture();
        var definition = baseline with { Officers = [.. baseline.Officers,
            new OfficerInitialState("captive", new OfficerState(7, 2, 1, new(50, 50, 50, 50), false)
                { Status = OfficerStatus.Captive })],
            Information = baseline.Information with { Relations = [new(1, 2, 80)] } };
        var session = GameSession.Start(definition, 42);
        var id = Guid.NewGuid();
        Assert.True(session.Execute(new("player"), new RecruitOfficersCommand(id, 1, 0, [2], 7)).Submission.Accepted);
        var before = session.View;
        var released = session.Execute(new("player"), new ReleasePrisonerCommand(Guid.NewGuid(), 1, 1, 7));
        Assert.True(released.Submission.Accepted);
        var fact = Assert.Single(released.Events.OfType<PersonnelJourneyInterruptedEvent>());
        Assert.Equal((id, 2, 1), (fact.TaskId, fact.OfficerId, fact.DestinationId));
        var (texts, content) = Presentation(session);
        var output = ExecutionPublication.Read(before, session.View, session.Messages(texts, before.World), texts, content, released.Events);
        Assert.Equal("journey-interrupted", Assert.Single(output.Messages).Message.Key);
        var prompts = ExecutionPublication.Read(before, session.View, session.Messages(texts, before.World), texts, content,
            released.Events, executionMap: false);
        Assert.Equal(["journey-interrupted", "journey-withdrawal"], prompts.Messages.Select(m => m.Message.Key));
        Assert.Empty(prompts.Records);
        Assert.Equal(2, output.Messages[0].SpeakerId);
        Assert.EndsWith("放弃登庸了。", Assert.Single(output.Records).Message.BbCode);
        var plan = BattlePresentationPlan.Create(before, session.View, released.Events, session.Messages(texts, before.World), texts, content);
        Assert.All(plan.Messages, m => Assert.Equal(BattleMessageChannel.Dialogue, m.Channel));
        Assert.Equal(output.Messages, plan.Messages.Select(m => m.Message));
        var remainder = ExecutionPublication.Read(before, session.View, session.Messages(texts, before.World), texts, content,
            released.Events, presentedFeedback: plan.PresentedFeedback);
        Assert.Empty(remainder.Messages); Assert.Empty(remainder.Records);
    }

    [Theory]
    [InlineData(false, true, "2:Ordered")]
    [InlineData(true, true, "2:Personnel")]
    [InlineData(true, false, null)]
    public void DailyArrivalsChooseOneChannelAndSilentMergesDoNotRepeat(bool returning, bool notify, string? expected)
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 42);
        var (texts, content) = Presentation(session);
        var before = session.View; var clock = before.World.Clock;
        var occurrence = new PersonnelArrivalOccurrence(1, 1, 10, notify, 1);
        DomainEvent[] facts = returning
            ? [new PersonnelReturnedEvent(clock, 2, 1, occurrence), new PersonnelReturnedEvent(clock, 3, 1, occurrence)]
            : [new OfficerMovedEvent(clock, 2, 1, 1, occurrence), new OfficerMovedEvent(clock, 3, 1, 1, occurrence)];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        if (expected is null) { Assert.Empty(output.Messages); Assert.Empty(output.Records); }
        else
        {
            Assert.Empty(output.Messages);
            var prompt = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts, executionMap: false);
            Assert.Equal(expected, Assert.Single(prompt.Messages).Message.BbCode);
            Assert.Empty(prompt.Records);
            Assert.Equal(expected, Assert.Single(output.Records).Message.BbCode);
        }
    }

    [Theory]
    [InlineData(false, "2:Personnel")]
    [InlineData(true, "1:Personnel")]
    public void ClosingReturnsFromSeparateSearchesGiveOneOrderedPromptWithoutIndividualRecords(bool mixed, string expected)
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 42);
        foreach (int officer in new[] { 3, 2 })
            Assert.True(session.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1,
                session.Snapshot.Simulation.NextSequence, [officer], 1)).Submission.Accepted);
        var before = session.View;
        var events = session.AdvanceXun().Events;
        // The original corps can be gone by the time its officer returns to the same city.
        if (mixed)
        {
            var simulation = before.World.Simulation;
            before = before.ForWorld(before.World with { Simulation = simulation with
            { Tasks = [..simulation.Tasks.Select(t => t.OfficerId == 3 ? t with { ControllerId = CorpsControl.ControllerId(7) } : t)] } });
        }
        var group = Assert.Single(events.OfType<PersonnelReturnGroupEvent>(), g => g.ForceId == 1);
        Assert.Equal(new[] { 2, 3 }, group.OfficerIds);
        var (texts, content) = Presentation(session);
        var context = session.Messages(texts, before.World);
        var arrivals = events.Where(e => e is PersonnelReturnGroupEvent or PersonnelReturnedEvent).ToArray();
        var output = ExecutionPublication.Read(before, session.View, context, texts, content, arrivals);
        Assert.Equal(expected, Assert.Single(output.Messages).Message.BbCode);
        Assert.Empty(output.Records);
        var plan = BattlePresentationPlan.Create(before, session.View, arrivals, context, texts, content);
        Assert.Equal(BattleMessageChannel.Dialogue, Assert.Single(plan.Messages).Channel);
        var remainder = ExecutionPublication.Read(before, session.View, context, texts, content, arrivals,
            presentedFeedback: plan.PresentedFeedback);
        Assert.Empty(remainder.Messages);
        Assert.Empty(remainder.Records);
    }

    [Fact]
    public void ClosingGroupAndFirstDailyArrivalOnSameDateUseSeparateChannels()
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 42);
        var before = session.View;
        var clock = new GameClock(190, 1, 11);
        DomainEvent[] events = [
            new PersonnelReturnedEvent(clock, 2, 1, new(1, 1, 10, false, 1)),
            new PersonnelReturnGroupEvent(clock, 1, 1, 1, 1, [2]),
            new PersonnelReturnGroupEvent(clock, 2, 2, 2, 4, [5, 6]),
            new PersonnelReturnedEvent(clock, 3, 1, new(1, 1, 10, true, 1))
        ];
        var (texts, content) = Presentation(session);
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, events);
        Assert.Equal("1:Personnel", Assert.Single(output.Messages).Message.BbCode);
        Assert.Equal("1:Personnel", Assert.Single(output.Records).Message.BbCode);
    }

    [Fact]
    public void InterruptedDiplomacyDoesNotAnnounceRefundBeforeArrival()
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var draft = new MissionDraft(session, 1, "gift"); draft.SetActor(2); draft.SetTarget(2);
        Assert.True(draft.SetGift(new(GiftKind.Money, 1000, null)));
        var command = Assert.IsType<GiftCommand>(draft.CreateCommand());
        Assert.True(session.Execute(new("player"), command).Submission.Accepted);
        var before = session.View;
        var (texts, content) = Presentation(session);
        DomainEvent[] facts = [new TaskCancelledEvent(command.CommandId, before.World.Clock, "invalid-target-or-executor"),
            new PersonnelJourneyInterruptedEvent(before.World.Clock, command.CommandId, 1, 2, "diplomacy-gift", null, 1, 1)];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        Assert.Single(output.Messages);
        string record = Assert.Single(output.Records).Message.BbCode;
        Assert.EndsWith("放弃赠与了。", record);
    }

    [Fact]
    public async Task AuthoredJourneyBindingsEvaluateAgainstTheOptionalRealPackage()
    {
        if (Environment.GetEnvironmentVariable("SAN9_PRESENTATION_CONTENT") is not { Length: > 0 } root) return;
        var package = await ClientContentFiles.LoadAsync(root);
        int force = package.Scenario.Forces.First(f => f.LeaderId is not null &&
            package.Scenario.Officers.Count(p => p.State.OwnerId == f.Id && p.State.IsServing) >= 4).Id;
        var session = GameSession.Start(package.Scenario with { PlayerForceId = force }, 42);
        var before = session.View; var clock = before.World.Clock;
        int ruler = before.World.Forces.Single(f => f.Id == force).LeaderId!.Value;
        var members = before.World.Officers.Where(p => p.OwnerId == force && p.IsServing && p.SettlementId is not null).Take(4).ToArray();
        int home = members[0].SettlementId!.Value;
        int? corps = before.World.Settlements.Single(s => s.Id == home).CorpsId;
        var context = session.Messages(package.Text);
        var returningMembers = members.Where(p => p.Id != ruler).Take(2).ToArray();
        DomainEvent[] separateReturns = returningMembers.Select((p, i) => (DomainEvent)new PersonnelReturnedEvent(
            clock, p.Id, home, new(force, ruler, 20 + i, true, corps))).ToArray();
        var separateOutput = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, separateReturns);
        Assert.Equal(2, separateOutput.Records.Count);
        for (int i = 0; i < returningMembers.Length; i++)
        {
            string text = separateOutput.Records[i].Message.BbCode;
            Assert.Contains(package.Text.Resolve(before.MessageSpeaker(returningMembers[i].Id).NameKey), text);
            Assert.DoesNotContain(package.Text.Resolve(before.MessageSpeaker(ruler).NameKey), text);
        }
        foreach (string kind in new[] { "personnel-move", "personnel-search", "personnel-recruit", "tactic-study",
            "strategy-alienate", "strategy-burn", "strategy-seize", "strategy-gossip", "diplomacy-gift",
            "diplomacy-attack-request", "diplomacy-prisoner-return", "diplomacy-surrender", "unit-strategy" })
        {
            DomainEvent[] facts = [new PersonnelJourneyInterruptedEvent(clock, Guid.NewGuid(), force, members[0].Id,
                kind, kind == "unit-strategy" ? UnitStrategyKind.Reinforce : null, home, corps)];
            var output = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, facts);
            Assert.Single(output.Messages); Assert.Single(output.Records);
        }
        foreach (bool returning in new[] { false, true })
            for (int count = 1; count <= members.Length; count++)
            {
                var occurrence = new PersonnelArrivalOccurrence(force, ruler, 10, true, corps);
                DomainEvent[] facts = members.Take(count).Select(p => returning
                    ? (DomainEvent)new PersonnelReturnedEvent(clock, p.Id, home, occurrence)
                    : new OfficerMovedEvent(clock, p.Id, home, home, occurrence)).ToArray();
                var output = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, facts);
                Assert.Empty(output.Messages); Assert.Single(output.Records);
                var prompts = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, facts, executionMap: false);
                Assert.Single(prompts.Messages); Assert.Empty(prompts.Records);
            }
        foreach (var resource in new[] { ResourceKind.Money, ResourceKind.Food })
        {
            DomainEvent[] facts = [new ReturnCargoDeliveredEvent(clock, Guid.NewGuid(), members[0].Id, force, home, corps, resource, 1000, 123)];
            var output = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, facts);
            Assert.Empty(output.Messages);
            var prompt = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, facts, executionMap: false);
            Assert.Empty(prompt.Records);
            Assert.Contains("123", Assert.Single(prompt.Messages).Message.BbCode);
            Assert.Contains("877", prompt.Messages[0].Message.BbCode);
            Assert.Contains("877", Assert.Single(output.Records).Message.BbCode);
            Assert.Equal(MapReportImportance.Detailed, output.Records[0].Importance);
            var group = new PersonnelReturnGroupEvent(clock, force, home, corps, ruler, [members[0].Id]);
            var closing = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, [facts[0], group]);
            Assert.Single(closing.Steps[0].Messages);
            Assert.Single(closing.Steps[1].Records);
            var plan = BattlePresentationPlan.Create(before, before, facts, context, package.Text, package.Presentation);
            Assert.Empty(plan.Messages); Assert.Single(plan.Records);
            var remainder = ExecutionPublication.Read(before, before, context, package.Text, package.Presentation, facts,
                presentedFeedback: plan.PresentedFeedback);
            Assert.Empty(remainder.Messages); Assert.Empty(remainder.Records);
        }
    }
}
