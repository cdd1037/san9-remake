using San9.Tests;
using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class GiftSessionTests
{
    [Fact]
    public void AuthoredDiplomacyPreferencesAreValidatedMappedAndCanChangeWhenLoading()
    {
        var content = Content();
        var treasure = content.Information.Treasures[0] with { FavoredOwnerIds = [21, 11], AutomaticDiplomacyOfferAllowed = false };
        var modified = content with { Information = content.Information with { Treasures = [treasure] } };
        var original = GameSession.Start(content, 42);
        var rule = treasure.ToRule();
        Assert.False(rule.AutomaticDiplomacyOfferAllowed);
        Assert.Equal(treasure.FavoredOwnerIds, rule.FavoredOwnerIds);
        foreach (var ids in new System.Collections.Immutable.ImmutableArray<int>[] { [999], [11, 11], default })
            Assert.Throws<InvalidDataException>(() => (modified with { Information = modified.Information with
                { Treasures = [treasure with { FavoredOwnerIds = ids }] } }).Validate());
        StateAssert.Equal(original.Capture(), SaveService.Decode(SaveService.Encode(original), modified).Capture());
    }

    [Theory]
    [InlineData("favoredOwnerIds")]
    [InlineData("automaticDiplomacyOfferAllowed")]
    [InlineData("retentionGroup")]
    [InlineData("name")]
    [InlineData("description")]
    [InlineData("imageKey")]
    [InlineData("abilityBonuses")]
    public void TreasureDiplomacyFieldsCannotBeSilentlyDefaultedWhenMissing(string field)
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(CanonicalJson.Text(Content().Information.Treasures[0]))!;
        Assert.True(json.AsObject().Remove(field));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<TreasureDefinition>(
            json.ToJsonString(), CanonicalJson.Options));
    }

    private static ScenarioInitialState Content() => new(ScenarioInitialState.CurrentSchemaVersion, "gifts", 190, 1, 1, 1,
        [new(1, "first", 1, 100) { LeaderId = 11 },
         new(2, "second", 2, 100) { LeaderId = 21 }],
        [new(1, "home", 1, 0, 0, 0, 100, 100, 0, []), new(2, "away", 2, 18, 0, 0, 100, 100, 0, [])], [], [])
    {
        Officers = [new("ruler", new(11, 1, 1, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler }),
            new("envoy", new(12, 1, 1, new(50, 50, 100, 50), false)),
            new("ruler2", new(21, 2, 2, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler }),
            new("envoy2", new(22, 2, 2, new(50, 50, 100, 50), false))],
        Information = new([], [], [new(9, "treasure", 0, 50, null)], [new San9.Core.Domain.CorpsState(1, 1, 11, new(100000, 100000)) { IsRoot = true }, new San9.Core.Domain.CorpsState(2, 2, 21, new(100000, 100000)) { IsRoot = true }], [new(9, new OfficerTreasurePlacement(11))])
    };

    [Fact]
    public void EnvoyCanBeManagedButTheDiplomaticGiftCannotBeConfiscated()
    {
        var content = Content();
        content = content with { Information = content.Information with
        {
            Offices = [new(401, "office", 15000, 8)],
            Treasures = [.. content.Information.Treasures, new(10, "other", 0, 5, null)],
            TreasureStates = [.. content.Information.TreasureStates, new(10, new OfficerTreasurePlacement(11))]
        } };
        var session = GameSession.Start(content, 42);
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(GiftKind.Treasure, 0, 9))).Submission.Accepted);
        var task = Assert.Single(session.Snapshot.Simulation.Tasks);
        Assert.Equal(CommandRejection.TreasureUnavailable, session.Execute(new("player"),
            new ConfiscateTreasureCommand(Guid.NewGuid(), 1, 1, 9)).Submission.Rejection);
        foreach (var kind in new[] { "reward", "rank", "bestow", "confiscate" })
        {
            var draft = new AppointmentDraft(session, 1, kind);
            if (kind == "rank") Assert.True(draft.AssignOffice(12, 401));
            if (kind is "bestow" or "confiscate") Assert.Equal(10, Assert.Single(draft.TreasureIds));
            Assert.True(draft.CanExecute);
            Assert.Equal(CommandRejection.None, draft.Submit().Rejection);
            Assert.Equal(task, Assert.Single(session.Snapshot.Simulation.Tasks));
        }
        Assert.NotNull(AppointmentDraft.UnavailableReasonKey(session.View, 1, "exile"));
        Assert.Equal(12, SaveService.Decode(SaveService.Encode(session), content).Snapshot.Treasures.Single(t => t.Id == 9).HolderId);
    }

    [Theory]
    [InlineData(GiftKind.Money, 10000u)]
    [InlineData(GiftKind.Food, 100000u)]
    [InlineData(GiftKind.Treasure, 0u)]
    public void GiftPaysOnceTransfersToAiAndReturnsWithSaveAndReplay(GiftKind kind, uint amount)
    {
        var content = Content();
        content = content with { Information = content.Information with { Corps = content.Information.Corps.Select(f => f with { Treasury = f.Treasury with { Food = 500000 } }).ToArray() } };
        var session = GameSession.Start(content, 42);
        var offer = new GiftOffer(kind, amount, kind == GiftKind.Treasure ? 9 : null);
        var beforeAdvice = session.Capture();
        Assert.Equal(session.GetGiftAdvice(1, 12, 2, offer), session.GetGiftAdvice(1, 12, 2, offer));
        StateAssert.Equal(beforeAdvice, session.Capture());
        uint before = kind == GiftKind.Food ? session.Snapshot.Corps.Where(c => c.IsRoot).OrderBy(c => c.OwnerId).ElementAt(0).Treasury.Food : session.Snapshot.Corps.Where(c => c.IsRoot).OrderBy(c => c.OwnerId).ElementAt(0).Treasury.Money;
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2, offer)).Submission.Accepted);
        Assert.Single(session.Snapshot.Simulation.Tasks);
        if (kind == GiftKind.Treasure) Assert.Equal(12, session.Snapshot.Treasures[0].HolderId);
        else Assert.Equal(before - amount, kind == GiftKind.Food ? session.Snapshot.Corps.Where(c => c.IsRoot).OrderBy(c => c.OwnerId).ElementAt(0).Treasury.Food : session.Snapshot.Corps.Where(c => c.IsRoot).OrderBy(c => c.OwnerId).ElementAt(0).Treasury.Money);
        // Fix the success roll: this case verifies payment and restoration, not acceptance probability.
        var outbound = session.Capture();
        session = GameSession.Restore(content, outbound with { World = outbound.World with
        {
            Simulation = outbound.World.Simulation with { Tasks = outbound.World.Simulation.Tasks.Select(t =>
                t with { Journey = t.Journey! with { SuccessRoll = 0 } }).ToImmutableArray() }
        } });
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        var result = session.AdvanceXun();
        EventAssert.Equal(result.Events, restored.AdvanceXun().Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
        var gift = Assert.Single(result.Events.OfType<GiftResolvedEvent>());
        Assert.True(gift.Accepted);
        Assert.Equal(amount, gift.Received);
        Assert.Equal(0u, gift.Spent);
        Assert.Equal(0u, gift.Returning);
        Assert.Equal(60, Assert.Single(session.Snapshot.Relations).Value);
        Assert.All(session.Snapshot.Simulation.Tasks, t => Assert.NotNull(t.Journey!.ReturnLeg));
        if (kind == GiftKind.Treasure) Assert.Equal(21, session.Snapshot.Treasures[0].HolderId);
        var returning = SaveService.Decode(SaveService.Encode(session), content);
        var visit = Assert.Single(returning.Ai.RecentDiplomacy);
        Assert.Equal((AiWork.Gift, 1, 2, gift.Clock), (visit.Work, visit.SenderId, visit.RecipientId, visit.Clock));
        Assert.False(returning.Ai.CanVisit(AiWork.Gift, 1, 2, new(190, 5, 1)));
        Assert.True(returning.Ai.CanVisit(AiWork.Gift, 1, 2, new(190, 5, 11)));
        var next = session.AdvanceXun();
        EventAssert.Equal(next.Events, returning.AdvanceXun().Events);
        Assert.Contains(next.Events.OfType<PersonnelReturnedEvent>(), e => e.OfficerId == 12 && e.Clock == new GameClock(190, 1, 13));
        Assert.DoesNotContain(session.Snapshot.Simulation.Tasks, t => t.OfficerId == 12);
        DecisionResponses.DeclineAll(session);
        DecisionResponses.DeclineAll(returning);
        StateAssert.Equal(session.Capture(), returning.Capture());
    }

    [Theory]
    [InlineData(true, GiftKind.Money)]
    [InlineData(false, GiftKind.Money)]
    [InlineData(true, GiftKind.Food)]
    [InlineData(false, GiftKind.Food)]
    [InlineData(true, GiftKind.Treasure)]
    [InlineData(false, GiftKind.Treasure)]
    public void PlayerAcceptsOrRejectsInMemoryAndReplaysFromOutboundSave(bool accept, GiftKind kind)
    {
        var content = Content();
        content = content with { Information = content.Information with
            { TreasureStates = [new(9, new OfficerTreasurePlacement(21))] } };
        uint amount = kind == GiftKind.Treasure ? 0u : GiftOffer.MinimumAmount(kind);
        var session = GameSession.Start(content, 42);
        session.EndControl(new("player"));
        Assert.True(session.Execute(new("ai:2"), new GiftCommand(Guid.NewGuid(), 2, 0, 22, 1,
            new(kind, amount, kind == GiftKind.Treasure ? 9 : null))).Submission.Accepted);
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        restored.AdvanceXun();
        var arriving = session.AdvanceXun();
        Assert.Equal(11, session.Snapshot.Clock.Day);
        Assert.DoesNotContain(arriving.Events, e => e is XunAdvancedEvent);
        Assert.Empty(arriving.Events.OfType<GiftResolvedEvent>());
        var pending = session.Snapshot.Simulation.PendingDailyTask!;
        Assert.Equal(TaskResolutionPhase.XunBoundary, pending.Phase);
        Assert.Equal(1, pending.RespondingForceId);
        Assert.Equal(AdviserOpinion.Unavailable, session.GetGiftAdvice(2, 21, 1, new(GiftKind.Money, 1000, null)).Opinion);
        Assert.Equal(SaveFailure.NotStable, Assert.Throws<SaveException>(() => SaveService.Encode(session)).Failure);
        var draft = DecisionDraftTests.DiplomacyDraft(session, "gift");
        Assert.Equal("gift", draft.Role);
        Assert.Equal(new San9.Application.Presentation.DiplomacyMeeting(pending.RemainingTaskIds[0], 1, 22), draft.Meeting);
        Assert.Equal(pending.RemainingTaskIds[0], draft.Diplomacy!.TaskId);
        Assert.Equal(new GiftOffer(kind, amount, kind == GiftKind.Treasure ? 9 : null), draft.Diplomacy.Gift);
        Assert.Equal(session.GetGiftReceiptPreview(draft.Diplomacy.TaskId), draft.Diplomacy.GiftReceipt);
        var response = draft.Options.Single(o => o.Role == (accept ? "accept" : "decline"))
            .CreateCommand(Guid.NewGuid(), session.Snapshot.Simulation.NextSequence, null, 0);
        var result = session.Execute(new(draft.ControllerId), response);
        Assert.True(result.Submission.Accepted);
        EventAssert.Equal(result.Events, restored.Execute(new("player"), response).Events);
        StateAssert.Equal(session.Capture(), restored.Capture());
        var gift = Assert.Single(result.Events.OfType<GiftResolvedEvent>());
        Assert.Equal(accept, gift.Accepted);
        Assert.False(session.Ai.CanVisit(AiWork.Gift, 2, 1, gift.Clock));
        Assert.Equal(accept ? amount : 0, gift.Received);
        Assert.Equal(accept ? 0 : amount, gift.Returning);
        Assert.Equal(0u, gift.Spent);
        Assert.Equal(amount, gift.Received + gift.Returning + gift.Spent);
        Assert.DoesNotContain(result.Events.OfType<ResourceChangedEvent>(), e => e.Reason is "gift-refused" or "gift-returned");
        var envoy = Assert.Single(session.Snapshot.Simulation.Tasks, t => t.OfficerId == 22);
        Assert.NotNull(envoy.Journey!.ReturnLeg);
        Assert.Equal(accept ? null : new ReturnCargo(gift.Offer, Refused: true), envoy.ReturnCargo);
        if (kind == GiftKind.Treasure)
            Assert.Equal(accept ? 11 : 22, session.Snapshot.Treasures.Single().HolderId);
        if (!accept) Assert.DoesNotContain(result.Events.OfType<OfficerAbilityGrownEvent>(), e => e.OfficerId == 22);
        var settled = session.Capture();
        var repeated = response with { CommandId = Guid.NewGuid(), Sequence = session.Snapshot.Simulation.NextSequence };
        Assert.False(session.Execute(new("player"), repeated).Submission.Accepted);
        StateAssert.Equal(settled, session.Capture());
        var returning = SaveService.Decode(SaveService.Encode(session), content);
        var home = session.AdvanceXun();
        EventAssert.Equal(home.Events, returning.AdvanceXun().Events);
        if (!accept && kind != GiftKind.Treasure)
        {
            var refund = Assert.Single(home.Events.OfType<ResourceChangedEvent>(), e => e.Reason == "gift-returned");
            Assert.Equal(new ResourceAccount(ResourceOwnerKind.Corps, 2), refund.Account);
            Assert.Equal(kind == GiftKind.Money ? ResourceKind.Money : ResourceKind.Food, refund.Resource);
            Assert.Equal(amount, refund.Actual);
            Assert.Equal(0, refund.SaturationLoss);
        }
        else Assert.Empty(home.Events.OfType<ReturnCargoDeliveredEvent>());
        if (kind == GiftKind.Treasure)
        {
            Assert.Equal(accept ? 11 : 21, session.Snapshot.Treasures.Single().HolderId);
            Assert.Equal(accept ? 0 : 1, home.Events.OfType<TreasureTransferredEvent>().Count(e => e.Reason == "gift-returned"));
        }
        Assert.DoesNotContain(session.Snapshot.Simulation.Tasks, t => t.OfficerId == 22);
    }

    [Fact]
    public void MovingHostChangesTheReturnDistanceWithoutReschedulingTheMeeting()
    {
        var basis = Content();
        var content = basis with { Settlements = [.. basis.Settlements,
            basis.Settlements[1] with { Id = 3, X = 90, NameKey = "far" }] };
        var session = GameSession.Start(content, 42);
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(GiftKind.Money, 1000, null))).Submission.Accepted);
        var saved = session.Capture();
        var outbound = Assert.Single(saved.World.Simulation.Tasks);
        session = GameSession.Restore(content, saved with { World = saved.World with
        {
            Officers = saved.World.Officers.Select(p => p.Id == 21 ? p with { SettlementId = 3 } : p).ToArray()
        } });
        var outcome = Assert.Single(session.AdvanceXun().Events.OfType<GiftResolvedEvent>());
        Assert.Equal(outbound.Due, outcome.Clock);
        var back = Assert.Single(session.Snapshot.Simulation.Tasks, t => t.OfficerId == 12).Journey!;
        Assert.Equal(3, back.ReturnLeg!.OriginPlaceId);
        Assert.Equal(session.View.Rules.Personnel.Places[3].Position, back.Route.Origin);
        Assert.Equal(back.Route.Days, back.ReturnLeg.CountdownDays);
        Assert.True(back.Route.Days > outbound.Journey!.Route.Days);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusedTreasureGoesToTheCurrentRulerOnlyIfStillHeld(bool taken)
    {
        var basis = Content();
        var content = basis with { Officers = [.. basis.Officers,
            new("successor", new(13, 1, 1, new(70, 70, 70, 70), false))] };
        var session = GameSession.Start(content, 42);
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(GiftKind.Treasure, 0, 9))).Submission.Accepted);
        var world = WorldState.Restore(session.Snapshot).BeginMutation();
        var outbound = Assert.Single(world.Simulation.Tasks);
        world.SetSimulation(world.Simulation with { Tasks = [] });
        GiftDiplomacy.Resolve(world, outbound, new() { Personnel = session.View.Rules.Personnel }, false, []);
        var back = Assert.Single(world.Simulation.Tasks);
        Assert.Equal(12, world.Treasures[9].HolderId);
        world.Replace(world.Forces[1] with { LeaderId = 13 });
        if (taken) PersonnelTreasures.Transfer(world, world.Treasures[9], 21, 2, "test-loss", []);
        List<DomainEvent> events = [];
        new PersonnelReturnRule(session.View.Rules.Personnel).Complete(world, back, events);
        Assert.Equal(taken ? 21 : 13, world.Treasures[9].HolderId);
        Assert.Equal(taken ? 0 : 1, events.OfType<TreasureTransferredEvent>().Count());
        Assert.Empty(events.OfType<ReturnCargoDeliveredEvent>());
    }

    [Fact]
    public void BoundaryContinuationRejectsMissingWrongOrUnknownPhaseAndNonXunTravel()
    {
        var content = Content();
        var session = GameSession.Start(content, 42);
        session.EndControl(new("player"));
        Assert.True(session.Execute(new("ai:2"), new GiftCommand(Guid.NewGuid(), 2, 0, 22, 1,
            new(GiftKind.Money, 1000, null))).Submission.Accepted);
        session.AdvanceXun();
        var snapshot = new SessionSnapshot(session.Snapshot, [], [], session.NextOperationSequence);
        var pending = snapshot.World.Simulation.PendingDailyTask!;
        foreach (var phase in new[] { TaskResolutionPhase.DailyCommands, (TaskResolutionPhase)99 })
        {
            var changed = snapshot with { World = snapshot.World with { Simulation = snapshot.World.Simulation with
                { PendingDailyTask = pending with { Phase = phase, XunStarted = snapshot.World.Clock } } } };
            Assert.Throws<ArgumentException>(() => GameSession.Restore(content, changed));
        }
        Assert.Equal(SaveFailure.NotStable, Assert.Throws<SaveException>(() => SaveService.Encode(session)).Failure);

        var fresh = GameSession.Start(content, 42);
        Assert.True(fresh.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(GiftKind.Money, 1000, null))).Submission.Accepted);
        var outbound = fresh.Capture();
        var task = Assert.Single(outbound.World.Simulation.Tasks);
        Assert.Throws<ArgumentException>(() => GameSession.Restore(content, outbound with { World = outbound.World with
            { Simulation = outbound.World.Simulation with { Tasks = [task with { Due = new(190, 1, 3) }] } } }));
    }

    [Fact]
    public void FixedSubmissionRollIgnoresUnrelatedCommandsAndRunSeed()
    {
        var content = Content();
        var first = GameSession.Start(content, 42);
        var second = GameSession.Start(content, 42);
        Assert.True(second.Execute(new("player"), new WaitCommand(Guid.NewGuid(), 1, 0)).Submission.Accepted);
        var snapshot = second.Capture();
        second = GameSession.Restore(content, snapshot with { World = snapshot.World with
            { Simulation = snapshot.World.Simulation with { RunSeed = 900 } } });
        var offer = new GiftOffer(GiftKind.Money, 1000, null);
        Assert.True(first.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2, offer)).Submission.Accepted);
        Assert.True(second.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 1, 12, 2, offer)).Submission.Accepted);
        Assert.Equal(Assert.Single(first.Snapshot.Simulation.Tasks).Journey!.SuccessRoll,
            Assert.Single(second.Snapshot.Simulation.Tasks).Journey!.SuccessRoll);
    }

    [Theory]
    [InlineData(14, 100, true)]
    [InlineData(15, 100, false)]
    [InlineData(14, 0, false)]
    public void AiUsesStrictThresholdAndLivePolitics(int roll, int politics, bool accepted)
    {
        var content = Content();
        var session = GameSession.Start(content, 42);
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(GiftKind.Money, 1000, null))).Submission.Accepted);
        var snapshot = session.Capture();
        var task = Assert.Single(snapshot.World.Simulation.Tasks);
        session = GameSession.Restore(content, snapshot with { World = snapshot.World with
        {
            Officers = snapshot.World.Officers.Select(o => o.Id == 12 ? o with
                { BaseAbilities = o.BaseAbilities with { Politics = politics } } : o).ToImmutableArray(),
            Simulation = snapshot.World.Simulation with { Tasks = [task with { Journey = task.Journey! with { SuccessRoll = roll } }] }
        } });
        var result = session.AdvanceXun();
        var gift = Assert.Single(result.Events.OfType<GiftResolvedEvent>());
        Assert.Equal(accepted, gift.Accepted);
        Assert.Equal(accepted ? 0u : 1000u, gift.Returning);
        Assert.Equal(0u, gift.Spent);
        Assert.DoesNotContain(result.Events.OfType<ResourceChangedEvent>(), e => e.Reason is "gift-refused" or "gift-returned");
        Assert.Equal(!accepted, session.Snapshot.Simulation.Tasks.Any(t => t is { OfficerId: 12, ReturnCargo.Refused: true }));
    }

    [Fact]
    public void TargetCapacityReportsEveryUndeliveredUnitAsSpent()
    {
        var content = Content();
        content = content with { Information = content.Information with { Corps = content.Information.Corps.Select(f => f.IsRoot && f.OwnerId == 2 ? f with { Treasury = f.Treasury with { Money = TreasuryRules.Capacity - 50 } } : f).ToArray() } };
        var session = GameSession.Start(content, 42);
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(GiftKind.Money, 10000, null))).Submission.Accepted);
        // Public capacity settlement is independent of automatic economics and residual searches.
        var outbound = session.Snapshot;
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(outbound with
        {
            Simulation = outbound.Simulation with { Tasks = outbound.Simulation.Tasks.Select(t =>
                t with { Journey = t.Journey! with { SuccessRoll = 0 } }).ToImmutableArray() }
        }));
        foreach (var seat in engine.Snapshot.Simulation.Controls) engine.EndControl(new(seat.ControllerId));
        uint room = TreasuryRules.Capacity - engine.Snapshot.Corps.Single(f => f.IsRoot && f.OwnerId == 2).Treasury.Money;
        var result = Assert.Single(engine.AdvanceXun().Events.OfType<GiftResolvedEvent>());
        Assert.True(result.Accepted);
        Assert.Equal(room, result.Received);
        Assert.Equal(10000u, result.Received + result.Spent);
    }

    [Theory]
    [InlineData(GiftKind.Money)]
    [InlineData(GiftKind.Food)]
    public void RefusedGiftUsesReceivingCorpsAndCapacityOnlyOnArrival(GiftKind kind)
    {
        uint amount = GiftOffer.MinimumAmount(kind);
        var session = GameSession.Start(Content(), 42);
        session.EndControl(new("player"));
        Assert.True(session.Execute(new("ai:2"), new GiftCommand(Guid.NewGuid(), 2, 0, 22, 1,
            new(kind, amount, null))).Submission.Accepted);
        session.AdvanceXun();
        var pending = session.Snapshot.Simulation.PendingDailyTask!;
        var result = session.Execute(new("player"), new RespondDailyTaskCommand(Guid.NewGuid(), 1,
            session.Snapshot.Simulation.NextSequence, pending.RemainingTaskIds[0], 0, false));
        Assert.True(result.Submission.Accepted);
        var gift = Assert.Single(result.Events.OfType<GiftResolvedEvent>());
        Assert.False(gift.Accepted);
        Assert.Equal((0u, amount, 0u), (gift.Received, gift.Returning, gift.Spent));
        Assert.DoesNotContain(result.Events.OfType<ResourceChangedEvent>(), e => e.Reason is "gift-refused" or "gift-returned");
        var world = WorldState.Restore(session.Snapshot).BeginMutation();
        var task = Assert.Single(world.Simulation.Tasks, t => t.OfficerId == 22);
        var root = world.Corps[2].Treasury;
        world.AddCorps(new(3, 2, 22, new(TreasuryRules.Capacity - 100, TreasuryRules.Capacity - 100)));
        world.Replace(world.Settlements[2] with { CorpsId = 3 });
        List<DomainEvent> events = [];
        new PersonnelReturnRule(session.View.Rules.Personnel).Complete(world, task, events);
        Assert.Equal(root, world.Corps[2].Treasury);
        var refund = Assert.Single(events.OfType<ResourceChangedEvent>(), e => e.Reason == "gift-returned");
        Assert.Equal(new ResourceAccount(ResourceOwnerKind.Corps, 3), refund.Account);
        Assert.Equal(100, refund.Actual);
        Assert.Equal((long)amount - 100, refund.SaturationLoss);
        var delivered = Assert.Single(events.OfType<ReturnCargoDeliveredEvent>());
        Assert.Equal((amount, 100u), (delivered.Amount, delivered.Received));

        var cancelled = WorldState.Restore(session.Snapshot).BeginMutation();
        events.Clear();
        TaskCancellation.Apply(cancelled, task, "test-return-cancel", events);
        Assert.Equal(amount, Assert.Single(events.OfType<ReturnCargoLostEvent>()).Amount);
        Assert.Empty(events.OfType<ResourceChangedEvent>());
    }

    [Fact]
    public void InvalidOffersAndInsufficientBalanceAreRejectedWithoutOccupationOrPayment()
    {
        var session = GameSession.Start(Content(), 42);
        var before = session.Capture();
        GiftOffer[] offers = [new(GiftKind.Money, 0, null), new(GiftKind.Money, 10, 9), new(GiftKind.Treasure, 1, 9),
            new(GiftKind.Treasure, 0, null), new((GiftKind)99, 1, null), new(GiftKind.Food, 1000000, null)];
        foreach (var offer in offers)
            Assert.False(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2, offer)).Submission.Accepted);
        StateAssert.Equal(before, session.Capture());
    }

    [Fact]
    public void CancellationAndTerminalCleanupSettleTheCurrentParcelAtMostOnce()
    {
        var session = GameSession.Start(Content(), 42);
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(GiftKind.Money, 5000, null))).Submission.Accepted);
        var world = WorldState.Restore(session.Snapshot).BeginMutation();
        var task = Assert.Single(world.Simulation.Tasks);
        var stale = task with { Gift = new(2, new(GiftKind.Money, 10000, null)) };
        var events = new List<DomainEvent>();
        TaskCancellation.Apply(world, stale, "test-cancel", events);
        TaskCancellation.Apply(world, task, "test-cancel", events);
        world.SetSimulation(world.Simulation with { TerminalReason = "player-defeated" });
        Assert.False(ResolutionPipeline.CheckTerminal(world, events));
        Assert.Empty(events.OfType<ResourceChangedEvent>());
        Assert.Equal(5000u, Assert.Single(events.OfType<ReturnCargoLostEvent>()).Amount);
        Assert.Single(events.OfType<TaskCancelledEvent>());
        Assert.Empty(world.Simulation.Tasks);
    }

    private static GameSession CancelledGift(GiftKind kind, out ScenarioInitialState content)
    {
        content = Content();
        var session = GameSession.Start(content, 42);
        Assert.True(session.Execute(new("player"), new GiftCommand(Guid.NewGuid(), 1, 0, 12, 2,
            new(kind, kind == GiftKind.Money ? 5000u : 50000u, null))).Submission.Accepted);
        var saved = session.Capture();
        session = GameSession.Restore(content, saved with { World = saved.World with
            { Forces = saved.World.Forces.Select(f => f.Id == 2 ? f with { LeaderId = null } : f).ToImmutableArray() } });
        var result = session.AdvanceXun();
        Assert.Empty(result.Events.OfType<GiftResolvedEvent>());
        Assert.DoesNotContain(result.Events.OfType<ResourceChangedEvent>(), e => e.Reason.StartsWith("gift-", StringComparison.Ordinal));
        Assert.NotNull(Assert.Single(session.Snapshot.Simulation.Tasks).ReturnCargo);
        return session;
    }

    [Theory]
    [InlineData(GiftKind.Money, ResourceKind.Money, 5000u)]
    [InlineData(GiftKind.Food, ResourceKind.Food, 50000u)]
    public void InvalidatedTargetReturnsPrepaidResourcesOnArrivalWithoutGiftEffects(GiftKind kind, ResourceKind resource, uint amount)
    {
        var session = CancelledGift(kind, out var content);
        Assert.Equal(new ReturnCargo(new(kind, amount, null), Refused: false), Assert.Single(session.Snapshot.Simulation.Tasks).ReturnCargo);
        session = SaveService.Decode(SaveService.Encode(session), content);
        var arrival = session.AdvanceXun();
        var refund = Assert.Single(arrival.Events.OfType<ResourceChangedEvent>(), e => e.Reason == "gift-returned");
        Assert.Equal((long)amount, refund.Actual);
        Assert.Equal(resource, Assert.Single(arrival.Events.OfType<ReturnCargoDeliveredEvent>()).Resource);
        Assert.All(session.Snapshot.Simulation.Tasks, t => Assert.NotNull(t.Journey!.ReturnLeg));
        Assert.DoesNotContain(session.AdvanceXun().Events.OfType<ResourceChangedEvent>(), e => e.Reason == "gift-returned");
    }

    [Fact]
    public void RedirectedReturnKeepsTheParcelAndSaturatesOnlyAtArrival()
    {
        var session = CancelledGift(GiftKind.Money, out var content);
        var state = session.Capture();
        var world = WorldState.Restore(state.World).BeginMutation();
        var old = Assert.Single(world.Simulation.Tasks);
        List<DomainEvent> redirect = [];
        TaskCancellation.Apply(world, old, "test-redirect", redirect, preserveCargo: true);
        PersonnelReturns.Start(world, old, session.View.Rules.Personnel, redirect, false, interrupted: true);
        var returning = Assert.Single(world.Simulation.Tasks);
        Assert.Equal(old.ReturnCargo, returning.ReturnCargo);
        Assert.Empty(redirect.OfType<ReturnCargoLostEvent>());
        Assert.Empty(redirect.OfType<ReturnCargoDeliveredEvent>());
        Assert.Empty(redirect.OfType<PersonnelJourneyInterruptedEvent>());
        var root = world.Corps[1];
        world.Replace(root with { Treasury = root.Treasury with { Money = TreasuryRules.Capacity - 100 } });
        session = GameSession.Restore(content, state with { World = world.CapturePresentation() });
        var arrival = session.AdvanceXun();
        var delivered = Assert.Single(arrival.Events.OfType<ReturnCargoDeliveredEvent>());
        Assert.Equal((5000u, 100u), (delivered.Amount, delivered.Received));
        Assert.Equal(4900, Assert.Single(arrival.Events.OfType<ResourceChangedEvent>(), e => e.Reason == "gift-returned").SaturationLoss);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CapturedOrDeadCarrierDoesNotRefundTheParcel(bool capture)
    {
        var session = CancelledGift(GiftKind.Money, out _);
        var world = WorldState.Restore(session.Snapshot).BeginMutation();
        var task = Assert.Single(world.Simulation.Tasks);
        List<DomainEvent> events = [];
        if (capture) PersonnelTransitions.Capture(world, 12, 2, null, session.View.Rules.Personnel, events);
        else Assert.True(OfficerDeath.Remove(world, 12, OfficerDeathCause.Natural, session.View.Rules.Personnel, events, false, out _));
        TaskCancellation.Apply(world, task, "duplicate-cleanup", events);
        Assert.Empty(world.Simulation.Tasks);
        Assert.Equal(5000u, Assert.Single(events.OfType<ReturnCargoLostEvent>()).Amount);
        Assert.Empty(events.OfType<ResourceChangedEvent>());
        Assert.Empty(events.OfType<ReturnCargoDeliveredEvent>());
    }

    [Fact]
    public void LosingTheLastHomeRecordsTheParcelLossWithoutRefunding()
    {
        var session = CancelledGift(GiftKind.Money, out _);
        var world = WorldState.Restore(session.Snapshot).BeginMutation();
        var task = Assert.Single(world.Simulation.Tasks);
        List<DomainEvent> events = [];
        world.Replace(world.Settlements[1] with { OwnerId = 2 });
        TaskCancellation.Apply(world, task, "test-home-lost", events, preserveCargo: true);
        PersonnelReturns.Start(world, task, session.View.Rules.Personnel, events, false, interrupted: true);
        Assert.Empty(world.Simulation.Tasks);
        Assert.Equal(5000u, Assert.Single(events.OfType<ReturnCargoLostEvent>()).Amount);
        Assert.Empty(events.OfType<ReturnCargoDeliveredEvent>());
        Assert.DoesNotContain(events.OfType<ResourceChangedEvent>(), e => e.Resource == ResourceKind.Money && e.Actual > 0);
    }
    [Theory]
    [InlineData(GiftKind.Money)]
    [InlineData(GiftKind.Food)]
    public void GiftReceiptPreviewPreservesPendingStateAndMatchesSaturatedSettlement(GiftKind kind)
    {
        var content = Content();
        content = content with { Information = content.Information with { Corps = content.Information.Corps
            .Select(c => c.OwnerId == 1 ? c with { Treasury = new(TreasuryRules.Capacity - 100, TreasuryRules.Capacity - 100) } : c).ToArray() } };
        var session = GameSession.Start(content, 42);
        session.EndControl(new("player"));
        var command = new GiftCommand(Guid.NewGuid(), 2, 0, 22, 1, new(kind, GiftOffer.MinimumAmount(kind), null));
        Assert.True(session.Execute(new("ai:2"), command).Submission.Accepted);
        session.AdvanceXun();
        var before = session.Snapshot;
        var preview = Assert.IsType<GiftReceiptPreview>(session.GetGiftReceiptPreview(command.CommandId));
        Assert.Equal(preview, session.GetGiftReceiptPreview(command.CommandId));
        StateAssert.Equal(before, session.Snapshot);
        Assert.Equal(TreasuryRules.Capacity, kind == GiftKind.Money ? preview.MoneyAfter : preview.FoodAfter);
        var pending = session.Snapshot.Simulation.Tasks.Single(t => t.Id == command.CommandId);
        var result = session.Execute(new("player"), new RespondDailyTaskCommand(Guid.NewGuid(), 1,
            session.Snapshot.Simulation.NextSequence, pending.Id, pending.ResolutionStep, true));
        Assert.True(result.Submission.Accepted);
        var receipt = Assert.Single(result.Events.OfType<GiftResolvedEvent>());
        Assert.Equal(kind == GiftKind.Money ? preview.MoneyAfter - preview.MoneyBefore : preview.FoodAfter - preview.FoodBefore, receipt.Received);
        Assert.InRange(receipt.Received, 1u, 999u);
    }

}
