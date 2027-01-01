using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed class TraineeSessionTests
{
    private static ScenarioInitialState Scenario()
    {
        static OfficerInitialState Person(int id, int force, int city, bool ruler = false) =>
            new($"officer.{id}", new(id, force, city, new(86, 90, 82, 88), false)
            {
                Status = ruler ? OfficerStatus.Ruler : OfficerStatus.Serving,
                Affinity = 11, LearnedTactics = [200, 201, 208, 229]
            });
        var tactics = Enumerable.Range(0, 31).Select(i => new TacticRule(200 + i, i < 15 ? i / 3 : 5 + (i - 15) / 4,
            TacticEffect.CounterConfusion, 0, 0, 240, true, false, [])).ToImmutableArray();
        return new(ScenarioInitialState.CurrentSchemaVersion, "trainee", 190, 2, 1, 1,
            [new(1, "force.1", 1, 100) { LeaderId = 1 }, new(2, "force.2", 2, 100) { LeaderId = 3 }],
            [new(1, "city.1", 1, 0, 0, 100, 600, 600, 100, []) { MaxCommerce = 1000 }, new(2, "city.2", 2, 2, 0, 100, 600, 600, 100, [])], [], [])
        {
            NaturalDeathsEnabled = false, CityIndependenceEnabled = false,
            Officers = [Person(1, 1, 1, true), Person(2, 1, 1), Person(3, 2, 2, true)],
            Trainees = new([new("陶", 12)], ["平"], ["月"], [new("face", PortraitGender.Male)],
                tactics.Select(t => t.Id).ToImmutableArray()),
            Military = new(4, 1, [0, 0, 0, 0], [new(0, 1, null)], [],
                [new(1, new(2, 2), new(1, 1)), new(2, new(12, 2), new(1, 1))]) { Tactics = tactics },
            Information = new([], [], [], [new(1, 1, 1, new(10000, 100000)) { IsRoot = true },
                new(2, 2, 3, new(10000, 100000)) { IsRoot = true }], [])
                { Tactics = tactics.Select(t => new TacticCatalogDefinition(t.Id, $"策{t.Id}")).ToArray() }
        };
    }

    private static TextCatalog Texts() => new(TextCatalog.CurrentSchemaVersion, new()
    {
        ["force.1"] = "张", ["force.2"] = "李", ["officer.1"] = "张元", ["officer.2"] = "齐山",
        ["officer.3"] = "李万", ["city.1"] = "江陵", ["city.2"] = "襄阳"
    });

    private static CommandPresentation Dialogue(TextCatalog texts)
    {
        var decisions = DecisionPresentations.Empty with
        {
            TrainingDemonstrations = Enumerable.Range(0, 31).Select(i => i < 15
                ? new TrainingDemonstration([new($"clip-{i}", 1, 200)]) : new TrainingDemonstration([], "still")).ToArray()
        };
        foreach (var line in Enum.GetValues<TrainingLine>())
        {
            string key = TrainingMessages.Key(line);
            string? speaker = line switch
            {
                TrainingLine.Audience => "discoverer",
                TrainingLine.Appoint or TrainingLine.Farewell => "ruler",
                TrainingLine.Accept or TrainingLine.Report => "mentor",
                TrainingLine.Gratitude or TrainingLine.Request => "student",
                _ => null
            };
            texts.Messages.Add(key, new([new MessageLiteral(line.ToString())]));
            decisions.Shared.Add(key, new(key, [], speaker));
        }
        void Biography(TrainingLine line, Dictionary<string, string> bindings, params MessageNode[] nodes)
        {
            string key = TrainingMessages.Key(line);
            texts.Messages[key] = new(nodes);
            decisions.Shared[key] = new(key, bindings);
        }
        var name = new MessageValue(new("property", "person.name", Arguments: [new("binding", "person.0")]));
        var text = new MessageValue(new("binding", "string.0"));
        Biography(TrainingLine.BiographyDiscovery, new() { ["person.0"] = "discoverer" },
            name, new MessageLiteral("发掘。"));
        Biography(TrainingLine.BiographyStudy, new() { ["person.0"] = "mentor", ["string.0"] = "focus" },
            new MessageLiteral("师从"), name, new MessageLiteral("，研习"), text, new MessageLiteral("。"));
        Biography(TrainingLine.BiographyService, new() { ["number.0"] = "year", ["string.0"] = "army" },
            new MessageValue(new("binding", "number.0")), new MessageLiteral("年入"), text, new MessageLiteral("军。"));
        return CommandPresentation.Empty with { Decisions = decisions };
    }

    private static TraineeState Waiting() => new()
    {
        ForceId = 1, DiscovererId = 2, Identity = new("陶", "平", "face", 12, false, 175), Trigger = 3,
        Affinity = 11, LifespanTier = 5, Personality = 2, Ambition = 9, Righteousness = 15,
        Initial = new(58, 48, 55, 61), Abilities = new(58, 48, 55, 61), Caps = new(95, 90, 84, 89),
        LearnedTactics = [200], MasteredCategories = [0, 2], Proficiencies = [120, 0, 0, 0, 0, 0, 0, 0, 0]
    };

    private static SessionSnapshot WithStudent(SessionSnapshot snapshot, TraineeState student) =>
        snapshot with { World = snapshot.World with { Simulation = snapshot.World.Simulation with
            { Trainees = snapshot.World.Simulation.Trainees.Add(1, student) } } };

    [Theory]
    [InlineData(44, 79, "不稔", "普通")]
    [InlineData(45, 80, "平凡", "有望")]
    [InlineData(54, 89, "平凡", "有望")]
    [InlineData(55, 90, "有能", "卓著")]
    [InlineData(64, 99, "有能", "卓著")]
    [InlineData(65, 100, "非凡", "杰出")]
    public void IntroductionRatesCurrentAbilityAndAbsoluteCap(int current, int cap, string now, string potential)
    {
        Assert.Equal(new("统率", now, potential), TrainingPresentation.Assess("统率", true, current, current, cap));
    }

    [Theory]
    [InlineData(5, 1000, false)]
    [InlineData(6, 999, false)]
    [InlineData(6, 1000, true)]
    public void IntroductionPraisesBothBreadthAndTotalProficiency(int count, int total, bool praised)
    {
        var scenario = Scenario();
        var student = Waiting() with
        {
            LearnedTactics = Enumerable.Range(200, count).ToImmutableSortedSet(),
            Proficiencies = [500, 0, 0, 0, 0, 0, 0, 0, total - 500]
        };
        var session = GameSession.Restore(scenario, WithStudent(GameSession.Start(scenario, 17).Capture(), student));
        var texts = Texts();
        var intro = TrainingDialogue.Introduction(session.View, session.Messages(texts), texts, Dialogue(texts).Decisions,
            1, new(TrainingChoice.Mentor, [1, 2], null, null));
        Assert.Equal(praised, intro.Any(m => m.Message.BbCode == "Expertise"));
    }

    [Theory]
    [InlineData(9, 0, "不彰", "毫无")]
    [InlineData(10, 1, "平凡", "些许")]
    [InlineData(17, 14, "平凡", "些许")]
    [InlineData(18, 15, "良好", "适当")]
    [InlineData(24, 29, "良好", "适当")]
    [InlineData(25, 30, "奇迹", "充分")]
    public void ProgressRatesGainsAndRemainingRoom(int gained, int room, string progress, string remaining)
    {
        Assert.Equal(new("政治", progress, remaining), TrainingPresentation.Assess("政治", false, 70, 70 - gained, 70 + room));
    }

    [Fact]
    public void TeachingShowsEachSuccessOnceBetweenInstructionAndResponse()
    {
        var session = GameSession.Start(Scenario(), 17);
        var texts = Texts();
        var content = Dialogue(texts).Decisions;
        var view = session.View;
        var fact = new TraineeEvent(view.World.Clock, 1, Waiting().Identity, TrainingNotice.Event, 2);
        string[] Steps(TraineeEvent e) => TrainingDialogue.Feedback(view, view, session.Messages(texts), texts, content, e)
            .Select(m => m.MotionFrames?.Single().Asset ?? m.Message.BbCode).ToArray();
        Assert.Equal(["Begin", "Show", "clip-1", "clip-0", "clip-2", "Success", "Satisfied", "StudentThree", "MentorOne"],
            Steps(fact with { EventId = 25, Learned = [201, 200, 202], MentorLearned = [202] }));
        Assert.Equal(["Begin", "Show", "clip-1", "clip-2", "Success", "Satisfied", "StudentTwo", "MentorOne"],
            Steps(fact with { EventId = 25, Learned = [201, 202], MentorLearned = [202] }));
        Assert.Equal(["Grasp", "GraspAnother"], Steps(fact with { EventId = 25, Learned = [215, 216] })[2..4]);
        Assert.Equal(["Meanwhile", "clip-2", "Insight", "Praise", "Together", "JointInsight"],
            Steps(fact with { EventId = 26, Learned = [202], MentorLearned = [202] }));
        Assert.Equal(["Meanwhile", "Demonstrate", "Obey", "clip-1", "Approve", "Thanks", "InsightNotice"],
            Steps(fact with { EventId = 27, Learned = [201] }));
    }

    [Theory]
    [InlineData(201, true, "FailTeaching", "Reflection")]
    [InlineData(202, true, "FailTeachingDiscovery", "SelfDoubt")]
    [InlineData(201, false, "FailStudy", "Examine")]
    [InlineData(202, false, "FailDiscovery", "Comfort")]
    public void FailedLessonReportsTheCauseWithoutAnyDemonstration(int tactic, bool teachingFailed, string student, string mentor)
    {
        var session = GameSession.Start(Scenario(), 17);
        var texts = Texts();
        var fact = new TraineeEvent(session.View.World.Clock, 1, Waiting().Identity, TrainingNotice.Event, 2, 25)
            { Lesson = 7, FailedTacticId = tactic, TeachingFailed = teachingFailed };
        var lines = TrainingDialogue.Feedback(session.View, session.View, session.Messages(texts), texts, Dialogue(texts).Decisions, fact);
        Assert.Equal(["Begin", "Show", student, mentor, "Failed"], lines.Select(m => m.Message.BbCode));
        Assert.DoesNotContain(lines, m => m.MotionFrames is not null || m.IllustrationRole is not null);
    }

    [Fact]
    public void DialogueUsesEventOutcomeAndWaitsForActualPlacement()
    {
        var scenario = Scenario();
        var pupil = Waiting() with { Stage = TraineeStage.Training, MentorId = 2, Remaining = 5, Evaluation = 1 };
        var session = GameSession.Restore(scenario, WithStudent(GameSession.Start(scenario, 17).Capture(), pupil));
        var texts = Texts();
        var presentation = Dialogue(texts);
        var content = presentation.Decisions;
        var context = session.Messages(texts);
        var view = session.View;
        var fact = new TraineeEvent(view.World.Clock, 1, pupil.Identity, TrainingNotice.Event, 2);
        string[] Lines(TraineeEvent e) => TrainingDialogue.Feedback(view, view, context, texts, content, e)
            .Select(m => m.Message.BbCode).ToArray();

        for (int i = 1; i <= 24; i++)
        {
            var lines = Lines(fact with { EventId = i });
            if (i is 6 or 8)
            {
                Assert.Empty(lines);
                var prompt = new TrainingPrompt(TrainingChoice.Mentor, [1], null, i);
                var intro = TrainingDialogue.Introduction(view, context, texts, content, 1, prompt);
                Assert.Equal(i == 6 ? "Allow" : "Release", intro.Last().Message.BbCode);
                if (i == 6) Assert.Equal("face", intro[1].Speaker!.PortraitRole);
            }
            else Assert.Equal("Meanwhile", lines[0]);
        }
        Assert.Equal("BackFromHome", Lines(fact with { Notice = TrainingNotice.Returned, EventId = 11 })[^1]);
        Assert.Equal(["LostJourney"], Lines(fact with { Notice = TrainingNotice.Lost, EventId = 12 }));
        var report = fact with { Notice = TrainingNotice.Midpoint, Practice = new(2, 40) };
        var messages = TrainingDialogue.Feedback(view, view, context, texts, content, report);
        Assert.True(messages[1].RequiresAcknowledgement);
        var silent = ExecutionPublication.Read(view, view, context, texts, presentation, [report], scenes: MessageSceneMode.Silent);
        Assert.Equal(messages[1], Assert.Single(silent.Messages));
        Assert.Equal(6, messages[1].Message.BbCode.Split('\n').Length);
        Assert.Equal("Steady", messages[2].Message.BbCode);
        Assert.Equal("Poor", Lines(report with { Practice = new(2, 0) })[2]);
        Assert.Equal("Slight", Lines(report with { Practice = new(2, 39) })[2]);
        Assert.Equal("Steady", Lines(report with { Practice = new(2, 59) })[2]);
        Assert.Equal("Excellent", Lines(report with { Practice = new(2, 60) })[2]);
        Assert.Equal("Farewell", Lines(fact with { Notice = TrainingNotice.Completed })[^1]);
        Assert.Equal(["Promote"], Lines(fact with { Notice = TrainingNotice.Promoted }));
    }

    [Fact]
    public void PromotionPublishesOnlyThisGraduateBeforeTheNextCommanderReport()
    {
        const int id = 1977759359;
        var fixture = Scenario();
        var ruler = fixture.Officers[0];
        var mentor = fixture.Officers[1];
        var scenario = fixture with
        {
            Month = 11, Day = 21,
            Information = fixture.Information with { Relations = [new(1, 2, 100)] },
            Military = fixture.Military! with { Formations = [new(7, 1, 0, 10000, 5, new(1, 1), TravelMode.Land)] },
            Units = [new(10, 1, new(7, 2), 100) { FormationId = 7, Morale = 70, CommanderId = 1, ServicePlaceId = 1 }],
            Officers = [ruler with { State = ruler.State with { SettlementId = null, UnitId = 10 } },
                mentor with { State = mentor.State with { BaseAbilities = new(86, 90, 82, 77) } },
                fixture.Officers[2], new("last", new(id - 1, 2, 2, new(30, 30, 30, 30), false))]
        };
        var student = Waiting() with { Stage = TraineeStage.Training, MentorId = 2, Remaining = 1,
            Abilities = new(58, 48, 55, 88) };
        var session = GameSession.Restore(scenario, WithStudent(GameSession.Start(scenario, 17).Capture(), student));
        var before = session.View;
        var world = before.World;
        var result = session.Apply(session.Request(new AdvanceOperation()));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        var after = session.View;
        Assert.Equal(new GameClock(190, 12, 1), after.World.Clock);
        var settled = session.Capture();
        var texts = Texts();
        const string role = "place-commander-changed";
        texts.Messages["commander"] = new([new MessageValue(new("property", "person.name", Arguments: [new("binding", "person.0")]))]);
        var line = new DecisionMessageDefinition("commander", new() { ["person.0"] = "actor" }, "actor");
        var content = Dialogue(texts) with { Progress = new(new() { [role] = line }, []) { Feedback = new() { [role] = line } } };
        var context = session.Messages(texts, world);
        var facts = result.Events.Where(e => e is TraineeEvent { Notice: TrainingNotice.Promoted } or CommanderChangedEvent { OfficerId: id }).ToArray();
        var promotion = Assert.IsType<TraineeEvent>(facts[0]);
        var change = Assert.IsType<CommanderChangedEvent>(facts[1]);
        Assert.Equal(id, promotion.OfficerId);
        var projected = new PresentationIdentity(before);
        projected.Apply(promotion);
        var recruit = projected.View.World.Officers.Single(p => p.Id == id);
        Assert.False(recruit.IsCommander);
        Assert.Equal(1, recruit.SettlementId);
        Assert.Equal("陶平", projected.View.World.Simulation.Graduates[id].Identity.Name);
        Assert.Equal(id, change.OfficerId);
        var publication = ExecutionPublication.Read(before, after, context, texts, content, result.Events);
        Assert.Contains(publication.Records, r => r.Message.BbCode == "陶平");
        var full = ExecutionPublication.Read(before, after, context, texts, content, facts);
        Assert.Equal("陶平", Assert.Single(full.Records).Message.BbCode);
        var resumed = ExecutionPublication.Read(before, after, context, texts, content, facts, startIndex: 1);
        Assert.Equal(full.Records, resumed.Records);
        var dialogue = ExecutionPublication.Read(before, after, context, texts, content, facts, executionMap: false, startIndex: 1);
        Assert.Equal(new CommandSpeaker("陶平", "张元"), Assert.Single(dialogue.Messages).Speaker);
        var plan = BattlePresentationPlan.Create(before, after, facts, context, texts, content);
        Assert.Equal(full.Records.Single(), Assert.Single(plan.Records).Record);
        var remaining = ExecutionPublication.Read(before, after, context, texts, content, facts, presentedFeedback: plan.PresentedFeedback);
        Assert.Empty(remaining.Records);
        Assert.Equal(full.Messages, remaining.Messages);
        var error = Assert.Throws<InvalidDataException>(() => ExecutionPublication.Read(before, after, context, texts, content, [change, promotion]));
        foreach (string detail in new[] { "CommanderChangedEvent", "index 0", "commander", "person.0", "1977759359" })
            Assert.Contains(detail, error.Message);
        var skipped = Assert.Throws<InvalidDataException>(() => ExecutionPublication.Read(before, after, context, texts,
            content, [change, promotion], startIndex: 1));
        foreach (string detail in new[] { "CommanderChangedEvent", "index 0", "Person 1977759359" })
            Assert.Contains(detail, skipped.Message);
        StateAssert.Equal(settled, session.Capture());
    }

    [Fact]
    public void StudentChoicesSaveReplayAndGraduateThroughThePublicSession()
    {
        var fixture = Scenario();
        // The scripted mentor must still serve the player when the student arrives.
        var scenario = fixture with { Information = fixture.Information with { Relations = [new(1, 2, 100)] } };
        var session = GameSession.Restore(scenario, WithStudent(GameSession.Start(scenario, 17).Capture(), Waiting()));
        var texts = Texts();
        var presentation = Dialogue(texts);
        Assert.Null(TrainingPresentation.Read(session.View, texts));
        var menu = new InformationQuery(session, texts);
        Assert.Equal(InformationCategory.Training, InformationQuery.MenuCategories.Last());
        Assert.False(menu.Available(InformationCategory.Training));
        string emptyHint = menu.MenuHint(InformationCategory.Training);
        byte[] initial = SaveService.Encode(session);
        var loaded = SaveService.Load(initial, scenario);
        Assert.NotEqual(session.Snapshot.Simulation.RunSeed, loaded.Snapshot.Simulation.RunSeed);
        StateAssert.Equal(session.Snapshot, loaded.Snapshot with
            { Simulation = loaded.Snapshot.Simulation with { RunSeed = session.Snapshot.Simulation.RunSeed, RandomStreams = session.Snapshot.Simulation.RandomStreams } });
        var header = CommandLogService.CreateHeader(session);
        var commands = new List<SessionRequest>();
        var events = new List<DomainEvent>();
        var notices = new List<CommandMessage>();
        void Apply(SessionRequest request)
        {
            commands.Add(request);
            var before = session.View;
            var result = session.Apply(request);
            Assert.Equal(SessionDisposition.Accepted, result.Disposition);
            events.AddRange(result.Events);
            var output = ExecutionPublication.Read(before, session.View, session.Messages(texts, before.World), texts,
                presentation, result.Events);
            var skipped = ExecutionPublication.Read(before, session.View, session.Messages(texts, before.World), texts,
                presentation, result.Events, presentedFeedback: output.FeedbackIds);
            Assert.Empty(skipped.Steps);
            notices.AddRange(output.Steps.SelectMany(step => step.Messages));
        }
        for (int step = 0; step < 26 && session.Snapshot.Simulation.Graduates.IsEmpty; step++)
        {
            Assert.Equal(3, session.Snapshot.Officers.Count);
            Apply(session.Request(new AdvanceOperation()));
            while (session.GetPendingResponse() is { } response)
            {
                var choice = Assert.IsType<ResponsePrompt<TrainingPrompt>>(response.Prompt).Value.Choice;
                var command = Answer(session, texts, presentation, choice);
                Apply(session.Request(new CommandOperation(command), id: command.CommandId));
            }
            if (session.Snapshot.Simulation.Trainees.GetValueOrDefault(1)?.Stage == TraineeStage.Training)
            {
                var query = new InformationQuery(session, texts);
                Assert.True(query.Available(InformationCategory.Training));
                Assert.NotEqual(emptyHint, query.MenuHint(InformationCategory.Training));
                Assert.Equal("齐山", query.Training!.Mentor);
                Assert.Equal(Waiting().Caps, query.Training.Caps);
                Assert.Equal(9, query.Training.Categories.Length);
                Assert.Contains("策200", query.Training.Categories[0].Tactics);
                var restored = SaveService.Decode(SaveService.Encode(session), scenario);
                StateAssert.Equal(session.Capture(), restored.Capture());
                session = restored;
            }
        }

        var graduate = Assert.Single(session.Snapshot.Simulation.Graduates);
        Assert.Equal(4, graduate.Key);
        Assert.Empty(session.Snapshot.Simulation.Trainees);
        Assert.False(new InformationQuery(session, texts).Available(InformationCategory.Training));
        Assert.Equal(4, session.Snapshot.Officers.Count);
        Assert.Equal(100, session.Snapshot.Officers.Single(p => p.Id == graduate.Key).Loyalty);
        Assert.Single(events.OfType<TraineeEvent>(), e => e.Notice == TrainingNotice.Promoted);
        Assert.Contains(events.OfType<TraineeEvent>(), e => e.EventId == 25);
        Assert.Single(notices, m => m.Message.BbCode == "Finished");
        Assert.Single(notices, m => m.Message.BbCode == "Promote");
        Assert.Equal(["Ask", "Gratitude", "Farewell", "Promote"], notices.TakeLast(4).Select(m => m.Message.BbCode));
        var thanks = Assert.Single(notices, m => m.Message.BbCode == "Gratitude");
        Assert.Null(thanks.SpeakerId);
        Assert.Equal("陶平", thanks.Speaker!.Name);
        Assert.Equal("face", thanks.Speaker.PortraitRole);
        Assert.Equal(1, notices[^2].SpeakerId);
        Assert.Single(session.History, h => h.Role == "trainee-promoted");
        AssertReplay(session, scenario, initial, header, commands, events);
        AssertGraduate(session, scenario, texts, presentation.Decisions, graduate);
    }

    private static GameCommand Answer(GameSession session, TextCatalog texts, CommandPresentation presentation, TrainingChoice choice)
    {
        Assert.Equal(SaveFailure.NotStable, Assert.Throws<SaveException>(() => SaveService.Encode(session)).Failure);
        var draft = DecisionDraft.Read(session, texts, presentation)!;
        Assert.Equal("陶平", draft.Training!.Name);
        Assert.Equal(Waiting().Caps, draft.Training.Caps);
        if (draft.Training.Stage == TraineeStage.Waiting)
        {
            Assert.Equal(new("统率", "有能", "有望"), draft.Training.Ratings[0]);
            Assert.Equal(new("智力", "平凡", "卓著"), draft.Training.Ratings[2]);
        }
        if (choice == TrainingChoice.Policy) Assert.Empty(draft.Introduction);
        if (choice == TrainingChoice.Mentor && draft.Training.Stage == TraineeStage.Waiting)
        {
            Assert.Equal("Arrival", draft.Introduction.First().Message.BbCode);
            Assert.Equal(2, draft.Introduction[1].SpeakerId);
            Assert.Equal("Plan", draft.Introduction.Last().Message.BbCode);
        }
        if (choice == TrainingChoice.Lesson)
            Assert.Equal(["Meanwhile", "Consult", "Consider"], draft.Introduction.Select(m => m.Message.BbCode));
        var option = choice == TrainingChoice.Policy ? draft.Options[2] : draft.Options[0];
        var command = option.CreateCommand(Guid.NewGuid(), session.Snapshot.Simulation.NextSequence,
            choice == TrainingChoice.Mentor ? 2 : null, 0);
        Assert.Equal(choice, Assert.IsType<ChooseTrainingCommand>(command).Choice);
        return command;
    }

    private static void AssertReplay(GameSession session, ScenarioInitialState scenario, byte[] initial, CommandLogHeader header,
        List<SessionRequest> commands, List<DomainEvent> events)
    {
        var replay = SaveService.Decode(initial, scenario);
        string file = Path.GetTempFileName();
        try
        {
            CommandLogService.Write(file, header, commands);
            List<DomainEvent> replayEvents = [];
            Assert.Equal(commands.Count, CommandLogService.Replay(file, replay, replayEvents.Add).Accepted);
            StateAssert.Equal(session.Capture(), replay.Capture());
            EventAssert.Equal(events, replayEvents);
        }
        finally { File.Delete(file); }
    }

    private static void AssertGraduate(GameSession session, ScenarioInitialState scenario, TextCatalog texts, DecisionPresentations decisions,
        KeyValuePair<int, TraineeGraduate> graduate)
    {
        var final = SaveService.Decode(SaveService.Encode(session), scenario);
        var catalog = new Dictionary<int, OfficerDefaults> { [graduate.Key] = OfficerDefaults.Create(graduate.Key) };
        var edited = GameSession.Restore(scenario with { OfficerCatalog = catalog }, final.Capture());
        Assert.Equal("陶平", edited.Snapshot.Simulation.Graduates[graduate.Key].Identity.Name);
        StateAssert.Equal(session.Capture(), final.Capture());
        var portraits = new Dictionary<string, string>();
        TrainingPresentation.BindGraduates(final, texts, decisions, portraits);
        Assert.Equal("face", portraits["information-person-4"]);
        var data = OfficerDetails.Read(final.View, texts, 4);
        Assert.Equal("陶平", data.Name);
        Assert.Contains("师从齐山", data.Biography);
        Assert.EndsWith("190年入张元军。", data.Biography);
        Assert.Equal(graduate.Value.Proficiencies, data.Tactics.Select(t => t.Proficiency));
        Assert.Contains(ChroniclePresentation.Read(final, texts, new([], [])).Lines, l => l.BbCode.Contains("陶平在齐山指导下学成出仕"));
        var person = MessageBinding.Reference(MessageEntityKind.Person, 4);
        Assert.Equal("陶平", final.Messages(texts).Query("person.name", [person]).Text);
        var order = final.Develop(new(1, 1, [graduate.Key], DomesticActivity.Commerce));
        Assert.True(order.Accepted, order.Rejection.ToString());
    }

    [Theory]
    [InlineData(1499, 0, "统率", "BiographyMentorChange", false, 4, 14, 6)]
    [InlineData(1499, 1, "武力", "BiographyHome", true, 7, 4, 11)]
    [InlineData(1500, 1, "兵法", "", true, 7, 8)]
    public void BiographyUsesGraduationFactsAfterTheArmyChangesItsTitle(int proficiency, int extraWar,
        string focus, string episode, bool titled, params int[] history)
    {
        var scenario = Scenario();
        scenario = scenario with { Information = scenario.Information with
            { CountryTitles = [new(new(1, true, true, false, [], []), "title", 1)] } };
        var initial = GameSession.Start(scenario, 17).Capture();
        var pupil = Waiting() with
        {
            Stage = TraineeStage.AwaitingPlacement, MentorId = 1, SubstituteIntroducerId = 1,
            Abilities = new(68 + extraWar, 58, 65, 71), Proficiencies = [1000,0,0,0,0,0,0,0,proficiency - 1000],
            History = [.. history]
        };
        static SessionSnapshot SetTitle(SessionSnapshot state, bool active) => state with { World = state.World with
            { Forces = state.World.Forces.Select(f => f.Id == 1 ? f with { CountryTitleId = active ? 1 : null } : f).ToArray() } };
        var session = GameSession.Restore(scenario, SetTitle(WithStudent(initial, pupil), titled));
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(new AdvanceOperation())).Disposition);
        var (id, graduate) = Assert.Single(session.Snapshot.Simulation.Graduates);
        string Read(GameSession source)
        {
            var texts = Texts();
            texts.Entries["title"] = "蜀";
            TrainingPresentation.BindGraduates(source, texts, Dialogue(texts).Decisions, new Dictionary<string, string>());
            return OfficerDetails.Read(source.View, texts, id).Biography;
        }
        string army = titled ? "蜀" : "张元";
        string expected = $"齐山发掘。师从张元，研习{focus}。{episode}190年入{army}军。";
        Assert.Equal(expected, Read(session));
        var changed = GameSession.Restore(scenario, SetTitle(session.Capture(), !titled));
        Assert.Equal(expected, Read(SaveService.Decode(SaveService.Encode(changed), scenario)));
        var snapshot = session.Capture();
        var sim = snapshot.World.Simulation;
        foreach (var bad in new[] { graduate with { RulerId = id }, graduate with { CountryTitleId = 999 } })
            Assert.Throws<ArgumentException>(() => GameSession.Restore(scenario, snapshot with { World = snapshot.World with
                { Simulation = sim with { Graduates = sim.Graduates.SetItem(id, bad) } } }));
    }

    [Fact]
    public void CompanionPausesTrainingWithoutChangingTheSaveOrConsumingTrainingRolls()
    {
        var scenario = Scenario();
        var pupil = Waiting() with { Stage = TraineeStage.Training, MentorId = 2, Remaining = 5, Evaluation = 1 };
        var session = GameSession.Restore(scenario, WithStudent(GameSession.Start(scenario, 17).Capture(), pupil));
        byte[] initial = SaveService.Encode(session);
        session.ConfigureCompanion(new() { TraineeDevelopmentEnabled = false });
        Assert.Equal(initial, SaveService.Encode(session));
        Assert.Equal("暂停修习　尚余5旬", TrainingPresentation.Read(session.View, Texts())!.Progress);
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(new AdvanceOperation())).Disposition);
        Assert.Null(session.GetPendingResponse());
        Assert.Equal(pupil, session.Snapshot.Simulation.Trainees[1]);
        Assert.DoesNotContain(session.Snapshot.Simulation.RandomStreams, r => r.Name.StartsWith("training-", StringComparison.Ordinal));
        var resumed = SaveService.Decode(SaveService.Encode(session), scenario);
        Assert.True(resumed.Companion.TraineeDevelopmentEnabled);
        Assert.Equal(5, resumed.Snapshot.Simulation.Trainees[1].Remaining);
        Assert.Equal(SessionDisposition.Accepted, resumed.Apply(resumed.Request(new AdvanceOperation())).Disposition);
        Assert.Equal(4, resumed.Snapshot.Simulation.Trainees[1].Remaining);
    }

    [Fact]
    public void PortraitAssignmentsAreAppliedByKeyAndDoNotRewriteExistingStudents()
    {
        var source = Scenario();
        static PortraitDefinition Face(string key) => new(1, new(key, "image.png", 240, 240, 3), new(0, 0), new(0, 0));
        var portraits = PortraitCatalog.WithDefaults([Face("face"), Face("other")], source.Trainees);
        Assert.Equal(PortraitGender.Male, portraits[0].Gender);
        var custom = Face("user/pack/id") with { Gender = PortraitGender.Female };
        var changed = PortraitCatalog.ApplyTo(source, [custom, portraits[0] with { Gender = PortraitGender.Unspecified }, portraits[1]]);
        Assert.Equal([new TraineePortrait("face", PortraitGender.Unspecified),
            new TraineePortrait("user/pack/id", PortraitGender.Female)], changed.Trainees!.Portraits.ToArray());
        var session = GameSession.Restore(source, WithStudent(GameSession.Start(source, 5).Capture(), Waiting()));
        var restored = SaveService.Decode(SaveService.Encode(session), changed);
        Assert.Equal(Waiting().Identity, restored.Snapshot.Simulation.Trainees[1].Identity);
    }

    [Fact]
    public void TrainingReferencesMustResolveInTheScenario()
    {
        var scenario = Scenario();
        var training = scenario.Trainees!;
        var shared = ScenarioDefinitions.From(scenario);
        Assert.Equal(training, shared.Trainees);
        var local = ScenarioDefinitionsOverrides.Between(shared, shared with { Trainees = null });
        Assert.Same(training, local.Apply(shared).Trainees);
        Assert.Throws<InvalidDataException>(() => (scenario with { Trainees = training with { Surnames = [new("陶", 999)] } }).Validate());
        Assert.Throws<InvalidDataException>(() => (scenario with { Information = scenario.Information with
            { Tactics = scenario.Information.Tactics[..^1] } }).Validate());
    }

    [Fact]
    public void RejectsInvalidStudentStateAndUnknownTrainingReferences()
    {
        var scenario = Scenario();
        var snapshot = GameSession.Start(scenario, 5).Capture();
        foreach (var bad in new[] { Waiting() with { DiscovererId = 404 }, Waiting() with { LearnedTactics = [201, 999] },
            Waiting() with { Caps = default }, Waiting() with { History = [4] },
            Waiting() with { Identity = Waiting().Identity with { PortraitKey = "unknown" } } })
            Assert.Throws<ArgumentException>(() => GameSession.Restore(scenario, WithStudent(snapshot, bad)));
        Assert.Throws<ArgumentException>(() => GameSession.Restore(scenario with { Trainees = null }, WithStudent(snapshot, Waiting())));
    }
}
