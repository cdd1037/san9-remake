using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed class WorldEventPresentationTests
{
    [Theory]
    [InlineData(1, 2, 1, true)]
    [InlineData(2, 1, 1, true)]
    [InlineData(1, 2, 1, false)]
    [InlineData(2, 3, 2, true)]
    public void BrokenRequestAnnouncesTheResponsibleForceAndItsPartner(int holder, int partner, int liable, bool loss)
    {
        var (session, texts, content) = Fixture();
        var before = session.View;
        var fact = new AttackRequestEndedEvent(before.World.Clock, new(holder, partner, 3, 3, 12), AttackRequestEndReason.Broken, liable)
            { TrustChange = loss ? -20 : 0, LoyaltyDecreased = loss };
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, [fact]);
        List<string> messages = [], records = [];
        if (holder == 1 || partner == 1)
        {
            messages.Add("request-broken"); records.Add("request-broken-record");
            if (loss) { messages.Add("request-expired-trust"); records.Add("request-expired-trust-record"); }
            if (loss && holder == 1) { messages.Add("request-expired-loyalty"); records.Add("request-expired-loyalty-record"); }
        }
        Assert.Equal(messages, output.Messages.Select(m => m.Message.Key));
        Assert.Equal(records, output.Records.Select(r => r.Message.Key));
    }

    private static (GameSession Session, TextCatalog Texts, CommandPresentation Content) Fixture()
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var messages = EventPresentationDefinition.RequiredRoles.ToDictionary(role => role, role => new MessageDefinition([new MessageLiteral(role)]));
        var definitions = messages.Keys.ToDictionary(role => role, role => new DecisionMessageDefinition(role, [],
            role is "war-declaration" or "founder-declaration" or "successor-declaration" or "consolidation-offer" or "alliance-formed-declaration" ? "actor" :
            role is "consolidation-reply" or "visit-greeting" or "visit-departure" or "women-teaching" ? "other" : null,
            role is "force-founded" or "city-independent" ? "founded" : null,
            role is "ruler-death" or "officer-death" or "captive-death" or "free-officer-death" ? "actor" : null));
        return (session, MissionScenario.Texts(session.View) with { Messages = messages }, CommandPresentation.Empty with
        { Events = new(definitions) { People = new() { ["emperor-first"] = 1, ["emperor-second"] = 21, ["messenger"] = 3, ["recommender"] = 2 } } });
    }

    [Theory]
    [InlineData(1, true, 10, true)]
    [InlineData(1, true, 0, false)]
    [InlineData(1, true, 0, true)]
    [InlineData(2, true, 20, true)]
    [InlineData(1, false, 0, false)]
    public void DeclarationUsesOccurrenceLossesAndPlayerDialogueGate(int attacker, bool declared, int loss, bool loyalty)
    {
        var (session, texts, content) = Fixture();
        var before = session.View;
        var fact = new WarDeclaredEvent(before.World.Clock, attacker, attacker == 1 ? 2 : 1, false)
            { DeclaredWar = declared, TrustLoss = loss, LoyaltyDecreased = loyalty };
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, [fact]);
        List<string> messages = [], records = [];
        if (declared)
        {
            if (attacker == 1) messages.Add("war-declaration");
            messages.Add("war-announcement"); records.Add("war-record");
            if (attacker == 1 && loss > 0) { messages.Add("war-trust"); records.Add("war-trust-record"); }
            if (attacker == 1 && loyalty) { messages.Add("war-loyalty"); records.Add("war-loyalty-record"); }
        }
        Assert.Equal(messages, output.Messages.Select(m => m.Message.Key));
        Assert.Equal(records, output.Records.Select(r => r.Message.Key));
        Assert.All(output.Messages, m => Assert.Null(m.MapSpeech));
        if (declared && attacker == 1)
            Assert.Equal(before.World.Forces.Single(f => f.Id == attacker).LeaderId, output.Messages[0].SpeakerId);
        var replay = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, [fact], presentedFeedback: output.FeedbackIds);
        Assert.Empty(replay.Messages); Assert.Empty(replay.Records);
    }

    [Theory]
    [InlineData(1, 2, true, true)]
    [InlineData(2, 1, true, true)]
    [InlineData(2, 3, true, true)]
    [InlineData(1, 2, false, true)]
    [InlineData(2, 1, false, true)]
    [InlineData(2, 3, false, true)]
    [InlineData(1, 2, true, false)]
    [InlineData(1, 2, false, false)]
    public void AttackRequestResultsUseCommittedChangesAndParticipantVisibility(int requested, int requester, bool fulfilled, bool changed)
    {
        var (session, texts, content) = Fixture();
        var before = session.View;
        var fact = new AttackRequestEndedEvent(before.World.Clock, new(requested, requester, 3, 3, 1),
            fulfilled ? AttackRequestEndReason.Fulfilled : AttackRequestEndReason.Expired, fulfilled ? null : requested)
        { TrustChange = changed ? fulfilled ? 10 : -20 : 0, LoyaltyDecreased = !fulfilled && changed };
        // The final snapshot deliberately has no corresponding delta: presentation must use the individual fact.
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, [fact]);
        List<string> expected = [], records = [];
        if (requested == 1 || requester == 1)
        {
            expected.Add(fulfilled ? "request-fulfilled" : "request-expired");
            if (fulfilled) records.Add("request-fulfilled");
            if (changed && (!fulfilled || requested == 1))
            {
                expected.Add(fulfilled ? "request-fulfilled-trust" : "request-expired-trust");
                records.Add(fulfilled ? "request-fulfilled-trust" : "request-expired-trust-record");
            }
            if (!fulfilled && changed && requested == 1)
            {
                expected.Add("request-expired-loyalty"); records.Add("request-expired-loyalty-record");
            }
        }
        Assert.Equal(expected, output.Messages.Select(m => m.Message.Key));
        Assert.Equal(records, output.Records.Select(r => r.Message.Key));
        Assert.All(output.Messages, m => { Assert.Null(m.Diplomacy); Assert.Null(m.FocusLocation); });
        var repeated = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, [fact], presentedFeedback: output.FeedbackIds);
        Assert.Empty(repeated.Messages); Assert.Empty(repeated.Records);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FoodExhaustionRetainsNarrationAndGradedRecordsWithoutReportingUnpaidLossesOnAFullySuppliedDay(bool starved)
    {
        var (session, texts, content) = Fixture();
        var before = session.View;
        var clock = before.World.Clock;
        DomainEvent[] facts = [new FoodExhaustedEvent(clock, 1, 1),
            new DailyAttritionEvent(clock, new(ResourceOwnerKind.Corps, 1), 10, null, starved, !starved, 50, 25, 25, 70, 67)];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        Assert.Equal(starved ? new[] { "food-exhausted", "starvation-loss" } : ["food-exhausted"],
            output.Messages.Select(m => m.Message.Key));
        Assert.Equal(starved ? new[] { "food-exhausted-record", "starvation-loss-record" } : ["food-exhausted-record"],
            output.Records.Select(r => r.Message.Key));
        Assert.Equal(MapReportImportance.Summary, output.Records[0].Importance);
        if (starved) Assert.Equal(MapReportImportance.Detailed, output.Records[1].Importance);
        Assert.All(output.Messages, m =>
        {
            Assert.Null(m.Speaker); Assert.Null(m.MapSpeech); Assert.Null(m.FocusLocation);
            Assert.Equal(clock, m.Message.Clock);
        });
        Assert.All(output.Records, r => Assert.Equal(before.PlaceCell(1), r.Location));
        var repeated = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts,
            presentedFeedback: output.FeedbackIds);
        Assert.Empty(repeated.Messages); Assert.Empty(repeated.Records);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FoodExhaustionVisibilityFollowsTheRootForceEvenForDelegatedCorps(bool player)
    {
        var (session, texts, content) = Fixture();
        int forceId = player ? 1 : 2;
        int leader = player ? 2 : 22;
        var before = session.View.ForWorld(session.Snapshot with
        {
            Corps = session.Snapshot.Corps.Append(new CorpsState(77, forceId, leader, new(100, 0))
                { }).ToImmutableArray()
        });
        var account = new ResourceAccount(ResourceOwnerKind.Corps, 77);
        DomainEvent[] facts = [new FoodExhaustedEvent(before.World.Clock, forceId, 77),
            new DailyAttritionEvent(before.World.Clock, account, 10, null, true, false, 50, 25, 25, 70, 67),
            new DailyAttritionEvent(before.World.Clock, account, null, 1, true, false, 100, 50, 50, 70, 67)];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts, before.World), texts, content, facts);
        Assert.Equal(player ? 2 : 0, output.Messages.Count);
        Assert.Equal(player ? 2 : 0, output.Records.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CaptiveDeathFollowsDetentionTransferWithoutChangingAllegiance(bool field, bool toPlayer)
    {
        var (session, texts, content) = Fixture();
        int previous = toPlayer ? 2 : 1, owner = toPlayer ? 1 : 2;
        int? place = field ? null : previous, unit = field ? previous * 10 : null;
        var world = session.Snapshot;
        var before = session.View.ForWorld(world with { Officers = world.Officers.Select(p => p.Id == 22
            ? p with { Status = OfficerStatus.Captive, OwnerId = 3, SettlementId = place, UnitId = unit } : p).ToArray() });
        const string role = "captive-death";
        texts.Messages[role] = new([new MessageValue(new("property", "force.name", Arguments: [new("binding", "force.0")]))]);
        content.Events!.Messages[role] = new(role, new() { ["force.0"] = "captor" }, "actor");
        content = content with { Progress = new(new() { [role] = new(role, new() { ["force.0"] = "force" }) }, []) };
        DomainEvent transfer = field ? new UnitTransferredEvent(world.Clock,
            world.Units.Single(u => u.Id == unit) with { OwnerId = owner, CorpsId = owner, Position = new(32, 12) }, previous)
            : new SettlementTransferredEvent(world.Clock, place!.Value, previous, owner);
        DomainEvent[] facts = [transfer, new OfficerDiedEvent(world.Clock, 22, OfficerDeathCause.Natural, OfficerStatus.Captive, 3, place, null, unit)];
        var context = session.Messages(texts, before.World);
        var output = ExecutionPublication.Read(before, before, context, texts, content, facts);
        var scene = Assert.Single(output.Messages);
        Assert.Equal(toPlayer ? "ruler" : "enemy-ruler", scene.Message.BbCode);
        Assert.Equal("third-ruler", scene.Speaker!.ForceName);
        if (toPlayer)
        {
            var report = Assert.Single(output.Records);
            Assert.Equal(scene.Message, report.Message);
            if (field) Assert.Equal(MapCoordinates.Cell(new(32, 12)), report.Location);
        }
        else Assert.Empty(output.Records);
        Assert.Equal(output.Records, ProgressMessages.Read(before, before, context, texts, content.Progress, facts));
    }

    [Theory]
    [InlineData(false, false, "commander")]
    [InlineData(true, false, "ruler")]
    [InlineData(true, true, "actor")]
    public void DeathReportsUseTheCurrentDirectLeader(bool dissolved, bool succession, string expected)
    {
        var (session, texts, content) = Fixture();
        var world = session.Snapshot;
        var before = session.View.ForWorld(world with
        {
            Corps = [.. world.Corps, new(7, 1, 2, new(0, 0))],
            Settlements = world.Settlements.Select(s => s.Id == 1 ? s with { CorpsId = 7 } : s).ToArray(),
            Officers = world.Officers.Select(p => p.Id == 22 ? p with { OwnerId = 1, SettlementId = 1 } : p).ToArray()
        });
        texts.Messages["direct"] = new([new MessageValue(new("property", "force.direct-leader-name", Arguments: [new("binding", "force.1")]))]);
        var line = new DecisionMessageDefinition("direct", new() { ["force.1"] = "corps" });
        content.Events!.Messages["officer-death"] = line;
        content = content with { Progress = new(new() { ["natural-death"] = line }, []) };
        List<DomainEvent> facts = [new CorpsLeaderChangedEvent(world.Clock, new(7, 1, 3, new(0, 0)), 2) { Occurrence = new(1, null, new(12, 7)) }];
        if (dissolved) facts.Add(new CorpsDissolvedEvent(world.Clock, 1, 7, 1));
        if (succession) facts.Add(new ForceLeaderChangedEvent(world.Clock, 1, 1, 2));
        facts.Add(new OfficerDiedEvent(world.Clock, 22, OfficerDeathCause.Natural, OfficerStatus.Serving, 1, 1, null, null));
        var output = ExecutionPublication.Read(before, before, session.Messages(texts, before.World), texts, content, facts, startIndex: facts.Count - 1);
        Assert.Equal(expected, Assert.Single(output.Messages).Message.BbCode);
        Assert.Equal(expected, Assert.Single(output.Records).Message.BbCode);
    }

    [Fact]
    public void CourtUsesTheLivingEmperorAndStillReportsInvestitureWhenTheLineEnds()
    {
        var (session, texts, content) = Fixture();
        var scenario = MissionScenario.Create() with { ImperialCourt = new([3, 22], []) };
        var before = new StrategySnapshot(scenario, session.Snapshot);
        var clock = before.World.Clock;
        var context = new WorldMessageContext(scenario, before.World, texts);
        const string introduction = "investiture-introduction";
        texts.Messages[introduction] = new([new MessageValue(new("property", "person.name", Arguments: [new("binding", "person.0")]))]);
        content.Events!.Messages[introduction] = new(introduction, new() { ["person.0"] = "emperor" });
        content.Events.Messages["abdication-emperor"] = new("abdication-emperor", [], "emperor");
        var investiture = new PeerageChangedEvent(clock, 1, null, 1, PeerageChangeKind.Investiture, null);
        DomainEvent[] facts = [investiture, new EmperorDeathEvent(clock, 3, 3, 22), investiture,
            new EmperorDeathEvent(clock, 22, 22, null), investiture];
        var output = ExecutionPublication.Read(before, before, context, texts, content, facts);
        Assert.Equal(["commander", "enemy-officer"], output.Messages.Where(m => m.Message.Key == introduction).Select(m => m.Message.BbCode));
        Assert.Equal(3, output.Messages.Count(m => m.Message.Key == "investiture-result"));
        var abdication = WorldEventPresentation.Read(before, before, context, texts, content.Events,
            [facts[1], investiture with { Kind = PeerageChangeKind.Abdication }], 1);
        Assert.Equal(22, Assert.Single(abdication.Messages, m => m.Message.Key == "abdication-emperor").SpeakerId);
        Assert.Equal(3, before.EmperorId);
    }

    [Fact]
    public void SearchActivationRevealsTheGroupBeforeItsNextDeclaration()
    {
        var (session, texts, content) = Fixture();
        var world = session.Snapshot;
        var before = session.View.ForWorld(world with
        {
            Forces = world.Forces.Select(f => f with { IsDormant = f.Id == 2 }).ToArray(),
            Settlements = world.Settlements.Select(s => s with { IsDormant = s.Id == 2 }).ToArray(),
            Officers = world.Officers.Select(p => p with { IsDormant = p.OwnerId == 2 }).ToArray()
        });
        var activation = new ForceActivatedBySearchEvent(world.Clock, "activation", 1, 2, 2, 2, [2], [21, 22, 23]);
        texts.Messages["war-announcement"] = new([new MessageValue(new("property", "force.name", Arguments: [new("binding", "force.0")]))]);
        content.Events!.Messages["war-announcement"] = new("war-announcement", new() { ["force.0"] = "force" }, "actor");
        DomainEvent[] facts = [activation, new WarDeclaredEvent(world.Clock, 2, 1, false) { DeclaredWar = true }];
        var resumed = ExecutionPublication.Read(before, session.View, session.Messages(texts, before.World), texts, content, facts, startIndex: 1);
        var line = Assert.Single(resumed.Messages);
        Assert.Equal("enemy-ruler", line.Message.BbCode);
        Assert.Equal(new CommandSpeaker("enemy-ruler", "enemy-ruler"), line.Speaker);
        var view = new PresentationTimeline(before, session.View, session.Messages(texts), facts).ViewAt(1);
        Assert.Equal(2, view.Settlements.Single(s => s.Id == 2).OwnerId);
        Assert.Contains(view.Officers, p => p.Id == 22);
        Assert.DoesNotContain(before.Officers, p => p.Id == 22);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FoundingCapturesItsOccurrenceIdentityEvenWhenTheFounderLaterChangesAllegiance(bool independent)
    {
        var (session, texts, content) = Fixture(); var before = session.View; var clock = before.World.Clock.NextDay();
        var force = new ForceState(1000, 100) { LeaderId = 22, ColorCode = 7, Origin = new(independent ? ForceCreationKind.CityIndependence : ForceCreationKind.EmptyCityUprising, 2, 1, clock) };
        var after = new StrategySnapshot(MissionScenario.Create(), before.World with
        { Forces = before.World.Forces.Append(force).ToImmutableArray(), Officers = before.World.Officers.Select(p => p.Id == 2 ? p with { OwnerId = 3, Status = OfficerStatus.Serving } : p).ToImmutableArray() });
        string resultRole = independent ? "city-independent" : "force-founded";
        texts.Messages[resultRole] = new([new MessageValue(new("property", "person.name", Arguments: [new("binding", "person.0")]))]);
        content.Events!.Messages[resultRole] = content.Events.Messages[resultRole] with { Bindings = new() { ["person.0"] = "actor" } };
        var created = new ForceCreationResult(force with { LeaderId = 2 }, new(1001, 1000, 2, new(0, 0)) { IsRoot = true });
        DomainEvent fact = independent ? new CityIndependenceEvent(clock, 1, 1, 1000, 2, [2, 3]) { Result = created }
            : new ForceFoundedEvent(clock, 1000, 1, 2, [2, 3]) { Result = created };
        var output = ExecutionPublication.Read(before, after, session.Messages(texts, before.World), texts, content, [fact]);
        Assert.Equal(new[] { "founder-declaration", resultRole }, output.Messages.Select(m => m.Message.Key));
        var declaration = output.Messages[0];
        Assert.False(declaration.WaitForMapSpeech); Assert.Null(declaration.MapSpeech);
        Assert.Equal(before.PlaceCell(1), declaration.FocusLocation);
        Assert.Equal(2, declaration.SpeakerId);
        Assert.Equal("actor", declaration.Speaker!.ForceName);
        Assert.Equal("actor", output.Messages[1].Message.BbCode); Assert.Equal("founded", output.Messages[1].SoundRole);
        Assert.Empty(output.Records);
        DomainEvent[] facts = [new PersonAffiliationChangedEvent(clock, 3, 1, 1,
            new(1000, OfficerStatus.Serving, null, 10, null)), fact,
            new ForceLeaderChangedEvent(clock, 1000, 2, 3)];
        var member = WorldEventPresentation.Read(before, after, session.Messages(texts), texts, content.Events, facts, 2);
        Assert.Equal(new CommandSpeaker("commander", "actor"), Assert.Single(member.Messages).Speaker);
        Assert.Equal(1000, new PresentationTimeline(before, after, session.Messages(texts), facts).ViewAt(2).Settlements.Single(s => s.Id == 1).OwnerId);
        StateAssert.Equal(before.World, session.Snapshot);
    }

    [Theory]
    [InlineData(MessageSceneMode.Standard, true, 2)]
    [InlineData(MessageSceneMode.Brief, true, 1)]
    [InlineData(MessageSceneMode.Brief, false, 0)]
    [InlineData(MessageSceneMode.Silent, true, 0)]
    [InlineData(MessageSceneMode.Silent, false, 0)]
    public void DeclarationUsesOnePolicyAcrossDailyPlaybackAndClosing(MessageSceneMode mode, bool player, int count)
    {
        var (session, texts, content) = Fixture();
        if (!player) session = GameSession.Start(MissionScenario.Create(), 42, playerForceIds: []);
        var view = session.View;
        DomainEvent[] facts = [new WarDeclaredEvent(view.World.Clock, 1, 2, false) { DeclaredWar = true }];
        var battle = BattlePresentationPlan.Create(view, view, facts, session.Messages(texts), texts, content, scenes: mode);
        Assert.Equal(count, battle.Messages.Count);
        Assert.Equal("war-record", Assert.Single(battle.Records).Record.Message.Key);
        var closing = ExecutionPublication.Read(view, view, session.Messages(texts), texts, content, facts,
            presentedFeedback: battle.PresentedFeedback, scenes: mode);
        Assert.Empty(closing.Steps);
    }

    [Theory]
    [InlineData(false, 3, "third-ruler")]
    [InlineData(true, 1, "ruler")]
    public void AffiliationDistinguishesThirdPartyDetentionFromRecruitment(bool recruited, int recipient, string force)
    {
        var (session, texts, _) = Fixture();
        var world = session.Snapshot;
        var before = session.View.ForWorld(world with { Officers = world.Officers.Select(p => p.Id == 22
            ? p with { Status = OfficerStatus.Captive, SettlementId = null, UnitId = 10 } : p).ToArray() });
        var change = new PersonAffiliationChangedEvent(world.Clock, 22, 2, 1, recruited
            ? new(recipient, OfficerStatus.Serving, 1, null, null) : new(recipient, OfficerStatus.Captive, null, 10, null));
        DomainEvent[] facts = [change, new WarDeclaredEvent(world.Clock, 3, 1, false) { DeclaredWar = true }];
        var timeline = new PresentationTimeline(before, before, session.Messages(texts, before.World), facts);
        var next = Assert.Single(timeline.Read(0, facts.Length));
        Assert.Equal(1, next.Index);
        var transferred = next.Before.World.Officers.Single(p => p.Id == 22);
        Assert.Equal(recipient, transferred.OwnerId);
        Assert.Equal(recruited ? 1 : (int?)null, transferred.SettlementId);
        Assert.Equal(recruited ? null : (int?)10, transferred.UnitId);
        Assert.Equal(recruited ? 0 : 1, next.Context.Query("person.is-captive", [ProgressMessageProducer.Person(22)]).Number);
        Assert.Equal(force, next.Context.Speaker(22).ForceName);
    }

    [Fact]
    public void ConsolidationRetainsBothOriginalAffiliationsAndMessages()
    {
        var (session, texts, content) = Fixture(); var before = session.View;
        var after = new StrategySnapshot(MissionScenario.Create(), before.World with
        {
            Officers = before.World.Officers
            .Select(p => p.OwnerId == 3 ? p with { OwnerId = 2 } : p).ToImmutableArray(),
            Forces = before.World.Forces
            .Select(f => f.Id == 3 ? f with { IsEliminated = true, LeaderId = null } : f).ToImmutableArray()
        });
        DomainEvent[] facts = [new PersonAffiliationChangedEvent(before.World.Clock, 31, 3, 3,
            new(2, OfficerStatus.Serving, 3, null, null)),
            new ForcesConsolidatedEvent(before.World.Clock, 2, 3, 10, 10, 20, 20) { AbsorbedLeaderId = 31 }];
        var first = ExecutionPublication.Read(before, after, session.Messages(texts), texts, content, facts);
        var brief = ExecutionPublication.Read(before, after, session.Messages(texts), texts, content, facts, scenes: MessageSceneMode.Brief);
        Assert.Equal("consolidation-result", Assert.Single(brief.Messages).Message.Key);
        Assert.Equal(3, brief.Records.Count);
        Assert.All(brief.Records, r => Assert.Equal(MapReportImportance.Detailed, r.Importance));
        var silent = ExecutionPublication.Read(before, after, session.Messages(texts), texts, content, facts, scenes: MessageSceneMode.Silent);
        Assert.Empty(silent.Messages);
        Assert.Equal("consolidation-result", Assert.Single(silent.Records, r => r.Importance == MapReportImportance.Summary).Message.Key);
        Assert.Equal(brief.Records, silent.Records.Skip(1));
        var speeches = first.Messages.Where(m => m.SpeakerId is not null).ToArray();
        Assert.Equal(new[] { "enemy-ruler", "third-ruler" }, speeches.Select(m => m.Speaker!.ForceName));
        Assert.All(first.Messages, m => { Assert.Null(m.MapSpeech); Assert.False(m.WaitForMapSpeech); });
        var repeated = ExecutionPublication.Read(before, after, session.Messages(texts), texts, content, facts);
        Assert.Equal(first.Messages, repeated.Messages); Assert.Equal(first.Records, repeated.Records);
        Assert.Empty(first.Records);
        var death = new OfficerDiedEvent(before.World.Clock, 31, OfficerDeathCause.Natural, OfficerStatus.Serving, 2, 3, null, null);
        DomainEvent[] sequence = [facts[0], new ForceEliminatedEvent(before.World.Clock, 3, false), facts[1], death];
        var resumed = ExecutionPublication.Read(before, after, session.Messages(texts), texts, content, sequence, startIndex: 2);
        Assert.Equal(first.Messages, resumed.Messages.SkipLast(1));
        Assert.Equal("officer-death", resumed.Messages.Last().Message.Key);
    }

    [Fact]
    public void AResultDoesNotCreateARecordWhenDialogueSharesTheSameTemplate()
    {
        var (session, texts, content) = Fixture();
        var before = session.View;
        texts.Messages["shared"] = new([new MessageValue(new("property", "person.name",
            Arguments: [new("binding", "person.0")]))]);
        content.Events!.Messages["consolidation-offer"] = new("shared", new() { ["person.0"] = "actor" }, "actor");
        content.Events.Messages["consolidation-result"] = new("shared", new() { ["person.0"] = "other" });
        DomainEvent[] facts = [new ForcesConsolidatedEvent(before.World.Clock, 2, 3, 10, 10, 20, 20) { AbsorbedLeaderId = 31 }];

        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);

        Assert.NotEqual(output.Messages[1].Message.BbCode, output.Messages[3].Message.BbCode);
        Assert.Empty(output.Records);
    }

    [Fact]
    public void ExecutionNarratesBeforeDeathAndSuccessionAndPreservesThePrisonersIdentity()
    {
        var (session, texts, content) = Fixture(); var before = session.View;
        foreach (string role in new[] { "execution-start", "execution-last-words", "execution-result" }) texts.Messages[role] = new([new MessageLiteral(role)]);
        content = content with { Execution = new(3, "execution-start", "execution-last-words", "execution-result", "execute") };
        DomainEvent[] facts = [new PrisonerExecutedEvent(before.World.Clock,1,21,new(2,true,1,PrisonerExecutionPath.CapturedRulerDisposition)),
            new OfficerDiedEvent(before.World.Clock,21,OfficerDeathCause.Execution,OfficerStatus.Ruler,2,2,null,null),
            new ForceLeaderChangedEvent(before.World.Clock,2,21,22),
            new ForceEliminatedEvent(before.World.Clock,3,false)];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        Assert.Equal(new[] { "execution-start", "execution-last-words", "execution-result", "ruler-death", "successor-declaration", "force-eliminated" },
            output.Messages.Select(m => m.Message.Key));
        var brief = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts, scenes: MessageSceneMode.Brief);
        Assert.Equal(["successor-declaration", "force-eliminated"], brief.Messages.Select(m => m.Message.Key));
        var silent = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts, scenes: MessageSceneMode.Silent);
        Assert.Empty(silent.Messages);
        Assert.Equal(["ruler-death", "successor-declaration", "force-eliminated"], silent.Records.Select(r => r.Message.Key));
        Assert.Equal("enemy-ruler", output.Messages[1].Speaker!.ForceName);
        Assert.Equal(21, output.Messages[3].IllustrationPersonId); Assert.True(output.Messages[3].IllustrationDeceased);
        Assert.Equal("force-eliminated-music", output.Messages[^1].BackgroundMusicRole);
        Assert.False(output.Messages[^1].BackgroundMusicLoop);
        Assert.All(output.Messages, m => { Assert.Null(m.MapSpeech); Assert.False(m.WaitForMapSpeech); });
        Assert.Empty(ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts, presentedFeedback: output.FeedbackIds).Messages);
    }

    [Fact]
    public void CoupOwnsItsVictimsAndSuccessionInsteadOfOpeningTheirScenesTwice()
    {
        var (session, texts, content) = Fixture(); var before = session.View;
        DomainEvent[] facts = [new OfficerDiedEvent(before.World.Clock,1,OfficerDeathCause.HistoricalEvent,OfficerStatus.Ruler,1,1,null,null),
            new ForceLeaderChangedEvent(before.World.Clock,1,1,2),new ChainedPlotEvent(before.World.Clock,ChainedPlotStep.Coup,1,1,2,[1])];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        Assert.Equal(new[] { "chained-coup", "ruler-death", "chained-result", "successor-declaration" }, output.Messages.Select(m => m.Message.Key));
        Assert.Equal("chained-coup", output.Messages[0].MovieRole);
        Assert.Empty(output.Records);
    }

    [Fact]
    public void AnEliminationAfterSuccessionUsesTheLeaderAtThatOccurrence()
    {
        var (session, texts, content) = Fixture(); var before = session.View;
        texts.Messages["force-eliminated"] = new([new MessageValue(new("property", "force.leader-name", Arguments: [new("binding", "force.0")]))]);
        content.Events!.Messages["force-eliminated"] = content.Events.Messages["force-eliminated"] with { Bindings = new() { ["force.0"] = "force" } };
        DomainEvent[] facts = [new ForceLeaderChangedEvent(before.World.Clock, 1, 1, 2), new ForceEliminatedEvent(before.World.Clock, 1, true)];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        Assert.Equal("actor", output.Messages[^1].Message.BbCode);
        Assert.Equal("actor", Assert.Single(ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts,
            presentedFeedback: ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, [facts[0]]).FeedbackIds).Messages).Message.BbCode);
        Assert.Equal(1, before.World.Forces.Single(f => f.Id == 1).LeaderId);
    }

    [Fact]
    public void ExplorationUsesUnbuiltRegionGeographyAndKeepsTheVisitorAsSpeaker()
    {
        var definition = MissionScenario.Create() with
        {
            UnbuiltPlaces = [new(99, new(60, 20))],
            RegionNameKeys = new(MissionScenario.Create().RegionNameKeys) { [99] = "home" },
            RegionCityIds = new(MissionScenario.Create().RegionCityIds) { [99] = 1 }
        };
        var session = GameSession.Start(definition, 42); var (_, texts, content) = Fixture(); var before = session.View;
        texts.Messages["visit-arrival"] = new([new MessageValue(new("property", "settlement.name",
            Arguments: [new("binding", "building.0")]))]);
        content.Events!.Messages["visit-arrival"] = new("visit-arrival", new() { ["building.0"] = "place" });
        DomainEvent[] facts = [new WomenVisitResolvedEvent(before.World.Clock, "women", 1, 2, 22, 99, 0)];
        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        Assert.Equal(texts.Resolve("home"), output.Messages[0].Message.BbCode);
        var speeches = output.Messages.Where(m => m.SpeakerId is not null).ToArray();
        Assert.NotEmpty(speeches);
        Assert.All(speeches, m =>
        {
            Assert.Equal(22, m.SpeakerId); Assert.Equal(texts.Resolve(before.MessageSpeaker(22).NameKey), m.Speaker!.Name);
            Assert.Null(m.MapSpeech); Assert.False(m.WaitForMapSpeech); Assert.Null(m.FocusLocation);
        });
    }

    [Fact]
    public void AllianceDecisionOwnsItsResultWhileAnAutomaticFormationStillHasACompleteScene()
    {
        var (session, texts, content) = Fixture(); var before = session.View;
        var pending = new StrategySnapshot(MissionScenario.Create(), before.World with
        {
            Simulation = before.World.Simulation with
            { PendingEvent = new AllianceEventSession(new(3, [1, 2], [new(1, null)])) }
        });
        DomainEvent[] facts = [new AllianceFormedEvent(before.World.Clock, new(3, 2, [1, 2], 12))];
        Assert.Empty(ExecutionPublication.Read(pending, before, session.Messages(texts), texts, content, facts).Messages);
        var automatic = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);
        Assert.Equal(before.World.Forces.Single(f => f.Id == 2).LeaderId,
            Assert.Single(automatic.Messages, m => m.Message.Key == "alliance-formed-declaration").SpeakerId);
        Assert.All(automatic.Messages, m => { Assert.Null(m.MapSpeech); Assert.False(m.WaitForMapSpeech); });
        Assert.Same(automatic.Messages.Last().Message, Assert.Single(automatic.Records).Message);
    }

    [Fact]
    public void AllianceEndingUsesTheLeaderOfAnAllianceFormedInTheSamePublication()
    {
        var (session, texts, content) = Fixture();
        var before = session.View;
        texts.Messages["alliance-leader-died"] = new([new MessageValue(new("property", "force.leader-name",
            Arguments: [new("binding", "force.0")]))]);
        content.Events!.Messages["alliance-leader-died"] = new("alliance-leader-died", new() { ["force.0"] = "leader-force" });
        DomainEvent[] facts = [new AllianceFormedEvent(before.World.Clock, new(3, 2, [1, 2], 12)),
            new AllianceEndedEvent(before.World.Clock, new(3, 2, [1, 2], 12), AllianceEndReason.LeaderDied, null)];

        var output = ExecutionPublication.Read(before, before, session.Messages(texts), texts, content, facts);

        Assert.Equal("enemy-ruler", output.Messages.Last().Message.BbCode);
    }

    [Fact]
    public void ConsecutiveBetrayalsUseMembershipBeforeEachDeparture()
    {
        var (session, texts, content) = Fixture();
        var before = new StrategySnapshot(MissionScenario.Create(), session.Snapshot with
        {
            Simulation = session.Snapshot.Simulation with { Alliance = new(4, 1, [1, 2, 3], 12) }
        });
        DomainEvent[] facts = [new AllianceMemberRemovedEvent(before.World.Clock, 2, new(4, 1, [1, 2, 3], 12), AllianceRemovalReason.Betrayal),
            new WarDeclaredEvent(before.World.Clock, 2, 1, true),
            new AllianceEndedEvent(before.World.Clock, new(4, 1, [1, 3], 12), AllianceEndReason.Betrayal, 3),
            new WarDeclaredEvent(before.World.Clock, 3, 1, true)];

        var output = ExecutionPublication.Read(before, before, session.Messages(texts, before.World), texts, content, facts);

        Assert.Equal(new[] { "alliance-member-left", "alliance-member-ended" }, output.Messages
            .Select(m => m.Message.Key).Where(key => key.StartsWith("alliance-member-", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task DeclarationAndConfirmationBindingsEvaluateAgainstTheOptionalRealClientPackage()
    {
        if (Environment.GetEnvironmentVariable("SAN9_PRESENTATION_CONTENT") is not { Length: > 0 } root) return;
        var manifest = await ScenarioContentFiles.ReadManifestAsync(root);
        string resourceRoot = ScenarioContentFiles.ResolveResourceRoot(root, manifest.ResourceRoot);
        // Exercise the affected bindings independently of player overrides and unrelated presentation contracts.
        using var authored = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(
            PackageFiles.Resolve(resourceRoot, manifest.Presentation), System.Text.Encoding.UTF8));
        var presentation = CommandPresentation.Empty with
        {
            Military = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DecisionMessageDefinition>>(
                authored.RootElement.GetProperty("military").GetRawText(), PackageFiles.JsonOptions)!,
            Events = System.Text.Json.JsonSerializer.Deserialize<EventPresentationDefinition>(
                authored.RootElement.GetProperty("events").GetRawText(), PackageFiles.JsonOptions)!
        };
        var library = await MessageLibraryFiles.LoadAsync(PackageFiles.Resolve(resourceRoot, manifest.SharedMessages!));
        int actor = 1, defender = 2, target = 3;
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var texts = MissionScenario.Texts(session.View) with { Messages = library };
        foreach (bool leader in new[] { true, false })
        {
            var world = session.Snapshot with { Simulation = session.Snapshot.Simulation with
                { Alliance = new(target, leader ? actor : defender, [actor, defender], 12) } };
            var view = session.View.ForWorld(world);
            var context = session.Messages(texts, world);
            var prompts = MilitaryCommandPresentation.Confirmations(view, actor, defender,
                AttackWarning.FriendlyRelations | AttackWarning.AllianceBetrayal | AttackWarning.AttackRequestBreach,
                context, presentation);
            Assert.Equal(3, prompts.Count);
            Assert.Contains("信赖", prompts[0].BbCode);
            Assert.Contains(leader ? "解散" : "脱离", prompts[1].BbCode);
            Assert.Contains("约定", prompts[2].BbCode);
            var fact = new WarDeclaredEvent(world.Clock, actor, defender, false)
                { DeclaredWar = true, TrustLoss = 10, LoyaltyDecreased = true };
            var output = ExecutionPublication.Read(view, view, context, texts, presentation, [fact]);
            Assert.Equal(4, output.Messages.Count); Assert.Equal(3, output.Records.Count);
            Assert.Equal(world.Forces.Single(f => f.Id == actor).LeaderId, output.Messages[0].SpeakerId);
            Assert.Contains("宣战", output.Messages[1].Message.BbCode);
            Assert.Contains("宣战", output.Records[0].Message.BbCode);
        }
    }

    [Fact]
    public async Task AuthoredEventBindingsEvaluateAgainstTheOptionalRealClientPackage()
    {
        if (Environment.GetEnvironmentVariable("SAN9_PRESENTATION_CONTENT") is not { Length: > 0 } root) return;
        var package = await ClientContentFiles.LoadAsync(root);
        int selectedForce = package.Scenario.Forces.First(f => !f.IsDormant && f.LeaderId is not null).Id;
        var session = GameSession.Start(package.Scenario, 42, playerForceIds: [selectedForce]);
        var before = session.View; var clock = before.World.Clock;
        int force = before.RequirePlayerForce(), ruler = before.World.Forces.Single(f => f.Id == force).LeaderId!.Value;
        int otherForce = before.World.Forces.First(f => f.Id != force && !f.IsDormant && f.LeaderId is not null).Id;
        int other = before.World.Forces.Single(f => f.Id == otherForce).LeaderId!.Value;
        int actor = before.World.Officers.First(p => p.OwnerId == force && p.IsServing && p.Id != ruler).Id;
        int place = before.World.Settlements.First(p => p.OwnerId == force && !p.IsDormant).Id;
        int rank = before.Information.Ranks.First().Id;
        var content = package.Presentation.Events!;
        DomainEvent[] facts = [
            new AttackRequestEndedEvent(clock, new(force, otherForce, place, otherForce, 1), AttackRequestEndReason.Fulfilled, null) { TrustChange = 10 },
            new AttackRequestEndedEvent(clock, new(force, otherForce, place, otherForce, 1), AttackRequestEndReason.Expired, force) { TrustChange = -20, LoyaltyDecreased = true },
            new ForcesConsolidatedEvent(clock,force,otherForce,0,0,0,0) { AbsorbedLeaderId = other },new ForceEliminatedEvent(clock,otherForce,false),
            new ForceLeaderChangedEvent(clock,force,ruler,actor),new OfficerDiedEvent(clock,actor,OfficerDeathCause.Natural,OfficerStatus.Serving,force,place,null,null),
            new EmperorDeathEvent(clock,content.People["emperor-first"],null,null),
            new RedCliffsEvent(clock,force,otherForce,[],[],0,10,10),new GuanduEvent(clock,force,otherForce,actor,other,[],[],0,0,10,10),
            new QiaoMarriageEvent(clock,force,ruler,actor,1,1,1,otherForce),new SunMarriageEvent(clock,actor,otherForce,force,place,null,true),
            new FiveTigersRecognizedEvent(clock,force,[actor],10),new ExpeditionMemorialEvent(clock,force,actor,[actor],10,true),
            new ForceActivatedBySearchEvent(clock,"activation",force,actor,otherForce,place,[],[]),
            new ImperialCeremonyResolvedEvent(clock,"ceremony",force,ruler,place,[actor]),new OfficerAbilityGrownEvent(clock,ruler,"leadership",90,95) { Occurrence = new(force,place,null) },
            new SageVisitResolvedEvent(clock,"sage",force,actor,other,place,[]),new DivinerVisitResolvedEvent(clock,"diviner",force,actor,other,place),
            new PhysicianVisitResolvedEvent(clock,"physician",force,actor,other,place,before.Information.Treasures.First().Id),
            new WomenVisitResolvedEvent(clock,"women",force,actor,other,place,before.Information.Tactics.First().Id),
            new SearchHealingResolvedEvent(clock,"healing",actor,place,other,[]),new TacticLearnedEvent(clock,actor,before.Information.Tactics.First().Id),
            .. Enum.GetValues<ChainedPlotStep>().Select(step=>(DomainEvent)new ChainedPlotEvent(clock,step,force,ruler,actor,[])),
            .. Enum.GetValues<ThreeVisitsStep>().Select(step=>(DomainEvent)new ThreeVisitsEvent(clock,step,ruler,actor,place)),
            .. Enum.GetValues<PeerageChangeKind>().Where(k=>k!=PeerageChangeKind.ShanyangGong).Select(kind=>(DomainEvent)new PeerageChangedEvent(clock,force,null,rank,kind,null)),
            new AllianceFormedEvent(clock,new(otherForce,force,[force],12)),new AllianceFormationFailedEvent(clock,otherForce,AllianceFormationFailure.InsufficientMembers),
            new AllianceVictoryEvent(clock,otherForce,force,AllianceVictoryCause.ForceDefeated,15),
            .. Enum.GetValues<AllianceEndReason>().Select(reason=>(DomainEvent)new AllianceEndedEvent(clock,new(otherForce,force,[force],12),reason,reason == AllianceEndReason.Betrayal ? force : null)),
            new EmperorTransferResolvedEvent(clock,force,before.EmperorId!.Value,place,EmperorTransferChoice.Support,true,false),
            new EmperorTransferResolvedEvent(clock,force,before.EmperorId!.Value,place,EmperorTransferChoice.Depose,true,false)];
        var occurrence = new StrategySnapshot(package.Scenario, before.World with
        {
            Simulation = before.World.Simulation with { Alliance = new(otherForce, force, [force], 12) }
        });
        var rewards = facts.Where(f => f is OfficerAbilityGrownEvent or TacticLearnedEvent).ToArray();
        foreach (var fact in facts)
        {
            // These are independent binding samples, not a valid chronological domain event stream.
            var output = WorldEventPresentation.Read(occurrence, occurrence, session.Messages(package.Text, occurrence.World),
                package.Text, content, [fact, .. rewards], 0);
            Assert.All(output.Messages, m => Assert.False(string.IsNullOrWhiteSpace(m.Message.BbCode)));
            Assert.All(output.Messages, m => { Assert.Null(m.MapSpeech); Assert.False(m.WaitForMapSpeech); });
            if (fact is PeerageChangedEvent { Kind: PeerageChangeKind.Investiture or PeerageChangeKind.Abdication })
            {
                var music = output.Messages.Where(m => m.BackgroundMusicRole is not null).ToArray();
                Assert.NotEmpty(music);
                Assert.All(music, m =>
                {
                    Assert.True(m.BackgroundMusicLoop);
                    Assert.Equal(package.Presentation.Sounds["diplomacy-music"], package.Presentation.Sounds[m.BackgroundMusicRole!]);
                });
            }
            foreach (var item in ChronicleHistory.Read(occurrence, occurrence, [fact]))
                Assert.False(string.IsNullOrWhiteSpace(ChroniclePresentation.Render(item,
                    session.Messages(package.Text, occurrence.World), occurrence, package.Text, package.Presentation.Chronicle!).BbCode));
        }
        int corpsId = before.World.Corps.Single(c => c.OwnerId == force && c.IsRoot).Id;
        DomainEvent[] supplyFacts = [new FoodExhaustedEvent(clock, force, corpsId),
            new DailyAttritionEvent(clock, new(ResourceOwnerKind.Corps, corpsId), null, place, true, false, 10, 5, 5, 70, 67)];
        var supply = ExecutionPublication.Read(before, before, session.Messages(package.Text), package.Text, package.Presentation, supplyFacts);
        Assert.Equal(2, supply.Messages.Count); Assert.Equal(2, supply.Records.Count);
        Assert.All(supply.Messages.Select(m => m.Message).Concat(supply.Records.Select(r => r.Message)),
            message => Assert.False(string.IsNullOrWhiteSpace(message.BbCode)));

        int enemyPlace = before.World.Settlements.First(p => p.OwnerId == otherForce && p.Kind == SettlementKind.City).Id;
        int thirdForce = before.World.Forces.First(f => f.Id != force && f.Id != otherForce && !f.IsDormant && !f.IsEliminated && f.LeaderId is not null).Id;
        var source = new BattleObjectContext(0, false, force, actor, null, place, false);
        var request = new AttackRequestState(otherForce, force, enemyPlace, thirdForce, 3);
        var founding = new ForceCreationResult(before.World.Forces.Single(f => f.Id == force),
            before.World.Corps.Single(c => c.OwnerId == force && c.IsRoot));
        DomainEvent[] journalSamples = [new AdviserAppointedEvent(clock, force, null, actor),
            new SettlementCapturedEvent(clock, enemyPlace, otherForce, new(0, false), false) { Source = source, Attacker = source, Result = before.World.Settlements.Single(s => s.Id == enemyPlace) },
            new SettlementTransferredEvent(clock, enemyPlace, otherForce, force), new ForceSurrenderedEvent(clock, otherForce, force, 0, 0, 0, 0, [], []),
            new SettlementDefectedEvent(clock, enemyPlace, otherForce, force, SettlementDefectionKind.Abandoned, other, []),
            new PersonnelTerritoryTransferredEvent(clock, enemyPlace, otherForce, force, other),
            new PrisonerExecutedEvent(clock, force, other, new(otherForce, false, ruler, PrisonerExecutionPath.StrategicCommand)),
            new PrisonerExecutedEvent(clock, force, other, new(otherForce, true, ruler, PrisonerExecutionPath.CapturedRulerDisposition)),
            new ForceFoundedEvent(clock, force, place, ruler, []) { Result = founding },
            new CityIndependenceEvent(clock, place, otherForce, force, ruler, []) { Result = founding },
            new AttackRequestEstablishedEvent(clock, request),
            .. Enum.GetValues<AttackRequestEndReason>().Select(reason => (DomainEvent)new AttackRequestEndedEvent(clock, request, reason, null)),
            new ImperialCeremonyResolvedEvent(clock, "test", force, ruler, place, []),
            new ChainedPlotEvent(clock, ChainedPlotStep.Prelude, force, ruler, actor, []),
            new ChainedPlotEvent(clock, ChainedPlotStep.Coup, force, ruler, actor, []),
            .. new[] { ThreeVisitsStep.Recommendation, ThreeVisitsStep.FirstVisit, ThreeVisitsStep.Recruitment }.Select(step => (DomainEvent)new ThreeVisitsEvent(clock, step, ruler, actor, place))];
        foreach (var fact in journalSamples)
        {
            foreach (var item in ChronicleHistory.Read(before, before, [fact]))
                Assert.NotEmpty(ChroniclePresentation.Render(item, session.Messages(package.Text), before, package.Text, package.Presentation.Chronicle!).BbCode);
        }
        if (before.Settlements.FirstOrDefault(p => p.OwnerId == force && p.FacilityTypeId is not null && p.Kind == SettlementKind.Facility) is { } facility)
        {
            foreach (DomainEvent fact in new DomainEvent[] { new FacilityDemolishedEvent(clock, facility.Id, place, force, facility.FacilityTypeId!.Value), new FacilityConstructionChangedEvent(clock, facility.Id, 0, "completed", 1, new(force, facility.FacilityTypeId!.Value, place, new(facility.X, facility.Y))) { Result = before.World.Settlements.Single(s => s.Id == facility.Id) } })
            foreach (var item in ChronicleHistory.Read(before, before, [fact]))
                Assert.NotEmpty(ChroniclePresentation.Render(item, session.Messages(package.Text), before, package.Text, package.Presentation.Chronicle!).BbCode);
        }
        // Detailed reports are real producer output, independent of player-only battle scenes.
        var npcSource = new BattleObjectContext(100003, false, otherForce, other, new(12, 7), enemyPlace, false);
        var npcTarget = new BattleObjectContext(100004, false, thirdForce,
            before.World.Forces.Single(f => f.Id == thirdForce).LeaderId, new(17, 7), enemyPlace, false);
        DomainEvent[] detailedFacts = [
            new SettlementCapturedEvent(clock, enemyPlace, otherForce, new(npcTarget.Id, false), false) { Source = npcTarget, Attacker = npcTarget, Result = before.World.Settlements.Single(s => s.Id == enemyPlace) },
            new FacilityDestroyedEvent(clock, enemyPlace, new(npcTarget.Id, false)) { Source = npcTarget, PreviousOwnerId = otherForce,
                Result = before.World.Settlements.Single(s => s.Id == enemyPlace) with { IsDestroyed = true, OwnerId = null } },
            new UnitDefeatedEvent(clock, npcSource, npcTarget, UnitTerminationReason.Defeated)];
        var reports = ProgressMessages.Read(before, before, session.Messages(package.Text), package.Text, package.Presentation.Progress!, detailedFacts);
        Assert.Equal(new[] { "messages.10120", "messages.9916", "messages.9994" }, reports.Select(r => r.Message.Key));
        Assert.All(reports, r => { Assert.Equal(MapReportImportance.Detailed, r.Importance); Assert.Null(r.ForceColorCode); });
        int tacticId = package.Presentation.Battle!.Tactics.First(p => !p.Value.Support).Key;
        var activation = new TacticActivatedEvent(clock, npcSource.Id, false, npcTarget.Id, false, tacticId, [new(other, tacticId)], false, 10)
            { Occurrence = new(npcSource, npcTarget, 0, 0, UnitCondition.Normal, null, null, null, false) };
        var battle = BattlePresentationPlan.Create(before, before, [activation], session.Messages(package.Text), package.Text, package.Presentation);
        Assert.Equal("messages.9972", Assert.Single(battle.Records).Record.Message.Key);
        Assert.Equal(MapReportImportance.Detailed, battle.Records[0].Record.Importance);
        Assert.Empty(battle.Messages); Assert.Empty(battle.Visuals);
        var chronicle = ChroniclePresentation.Read(session, package.Text, package.Presentation.Chronicle!);
        Assert.NotEmpty(chronicle.Lines);
        foreach (string role in ChroniclePresentationDefinition.HintRoles)
            Assert.NotEmpty(ChroniclePresentation.Hint(session, package.Text, package.Presentation.Chronicle!, role));
        StateAssert.Equal(before.World, session.Snapshot);
    }

}
