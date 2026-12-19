using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

public sealed record TrainingCategory(string Name, int Proficiency, bool Mastered, string Tactics);
public sealed record TrainingRating(string Ability, string Assessment, string Potential);
public sealed record TrainingReport(string Name, string Portrait, string Profile, string Discoverer, string Mentor,
    string Policy, string Progress, TraineeStage Stage, OfficerAbilities Current, OfficerAbilities Gain, OfficerAbilities Caps,
    TrainingRating[] Ratings, TrainingCategory[] Categories, string[] History);

/// <summary>Visible training facts only. Internal evaluation and preselected lesson are deliberately absent.</summary>
public static class TrainingPresentation
{
    internal static readonly (string Name, Func<OfficerAbilities, int> Read)[] Abilities =
        [("统率", a => a.Leadership), ("武力", a => a.War), ("智力", a => a.Intelligence), ("政治", a => a.Politics)];
    private static readonly string[] Policies = ["均衡", "严格", "躬亲"];
    private static readonly string[] Lessons =
    [
        "发展兵法", "传授知识", "集中讲义", "实施特训", "参加教练", "学习简单兵法", "学习困难兵法",
        "锻炼武术", "锻炼弓术", "锻炼马术", "学习操船", "学习铺设", "学习医术", "阐扬无为", "深山修行", "听任导师指导"
    ];
    private static readonly string[] Events =
    [
        "", "仰慕导师，发奋研习", "因仰慕导师而分心", "与导师争论", "生病休养", "延长指导三旬",
        "获准另投师门", "换师未获准", "导师辞任", "不堪管教，离营出走", "接受劝说，继续研习",
        "暂时返乡", "获准外出游历", "放弃远行，留下研习", "与导师发生冲突", "领会了导师的用意",
        "未解导师之意", "受到导师勉励", "受到导师斥责", "与导师渐渐亲近", "对自己的才能失去信心",
        "在严格训练中振作起来", "因训练过严而消沉", "连日训练，疲惫不适", "身体好转", "研习兵法", "共同领悟", "习得兵法"
    ];

    internal static OfficerDisplayDefinition Display(int id, TraineeGraduate graduate) =>
        new($"officer.{id}", null, $"officer-biography.{id}", graduate.Identity.FlagGlyph);

    private static OfficerAbilities Gain(OfficerAbilities initial, OfficerAbilities final) =>
        new(final.War - initial.War, final.Intelligence - initial.Intelligence, final.Politics - initial.Politics,
            final.Leadership - initial.Leadership);

    internal static string Person(StrategySnapshot view, TextCatalog texts, int id) =>
        view.World.Simulation.Graduates.TryGetValue(id, out var g) ? g.Identity.Name : texts.Resolve(view.DecisionPerson(id).NameKey);

    internal static TraineeState? VisibleStudent(StrategySnapshot view)
    {
        var sim = view.World.Simulation;
        if (view.PlayerForceId is not int force || !sim.Trainees.TryGetValue(force, out var t)) return null;
        return t.Stage != TraineeStage.Waiting || sim.PendingTraining?.ForceId == force ? t : null;
    }

    public static TrainingReport? Read(StrategySnapshot view, TextCatalog texts)
    {
        if (VisibleStudent(view) is not { } t) return null;
        var sim = view.World.Simulation;
        var identity = t.Identity;
        string gender = identity.Female ? "女" : "男";
        string profile = $"{gender}　{GameYear.InclusiveYears(identity.BirthYear, view.Year)}岁　{OfficerCatalog.PersonalityName(t.Personality)}";
        if (t.Injury > 0) profile += "　负伤";
        int? mentor = sim.PendingTraining?.SelectedMentor ?? t.MentorId;
        string progress = t.Stage switch
        {
            TraineeStage.Waiting => "待拜师",
            TraineeStage.AwaitingPlacement => "学成待命",
            _ when !view.Companion.TraineeDevelopmentEnabled => $"暂停修习　尚余{t.Remaining}旬",
            _ when t.Remaining == 0 => "最后一旬",
            _ => $"{(t.Away ? "离营" : t.Extended ? "延修" : "修习中")}　尚余{t.Remaining}旬"
        };
        var groups = view.Rules.Personnel.Training!.Lessons.Where(lesson => t.LearnedTactics.Contains(lesson.Id))
            .ToLookup(lesson => lesson.Category!.Value);
        var names = view.Information.Tactics.ToDictionary(p => p.Id, p => p.Name);
        var categories = OfficerCatalog.TacticCategories.Select((name, i) => new TrainingCategory(name, t.Proficiencies[i],
            t.MasteredCategories.Contains(i), string.Join("　", groups[i].Select(tactic => names[tactic.Id])))).ToArray();
        return new(identity.Name, identity.PortraitKey, profile, Person(view, texts, t.IntroducerId),
            mentor is int id ? Person(view, texts, id) : "待选", t.Stage == TraineeStage.Waiting ||
            sim.PendingTraining?.Choice == TrainingChoice.Policy ? "待定" : Policies[(int)t.Policy],
            progress, t.Stage, t.Current, Gain(t.Initial, t.Abilities), t.Caps, Ratings(t), categories,
            t.History.Select(i => Events[i]).ToArray());
    }

    internal static TrainingRating[] Ratings(TraineeState t)
    {
        var current = t.Current;
        return Abilities.Select(a => Assess(a.Name, t.Stage == TraineeStage.Waiting,
            a.Read(current), a.Read(t.Initial), a.Read(t.Caps))).ToArray();
    }

    internal static TrainingRating Assess(string name, bool introduction, int current, int initial, int cap)
    {
        if (introduction)
            return new(name,
                current switch { < 45 => "不稔", < 55 => "平凡", < 65 => "有能", _ => "非凡" },
                cap switch { < 80 => "普通", < 90 => "有望", < 100 => "卓著", _ => "杰出" });
        return new(name,
            (current - initial) switch { < 10 => "不彰", < 18 => "平凡", < 25 => "良好", _ => "奇迹" },
            (cap - current) switch { <= 0 => "毫无", < 15 => "些许", < 30 => "适当", _ => "充分" });
    }

    /// <summary>Populate a session-owned text and portrait overlay after restore or a promotion.</summary>
    public static void BindGraduates(GameSession session, TextCatalog texts, DecisionPresentations content,
        IDictionary<string, string> roles)
    {
        var view = session.View;
        var context = session.Messages(texts);
        foreach (var (id, g) in view.World.Simulation.Graduates)
        {
            var person = Display(id, g);
            string surname = $"officer-surname.{id}", given = $"officer-given-name.{id}";
            texts.Entries[person.NameKey] = MessageMarkup.Escape(g.Identity.Name);
            texts.Entries[surname] = MessageMarkup.Escape(g.Identity.Surname);
            texts.Entries[given] = MessageMarkup.Escape(g.Identity.GivenName);
            texts.Entries[person.BiographyKey!] = Biography(view, context, texts, content, g);
            texts.MessagePeople[id] = new(surname, given, g.Identity.PortraitKey);
            roles[$"information-person-{id}"] = roles[$"catalog-person-{id}"] = g.Identity.PortraitKey;
        }
    }

    // RE-0149: the first matching event wins, irrespective of its position in the three history slots.
    private static readonly (int Event, TrainingLine Line)[] BiographyEvents =
    [
        (6, TrainingLine.BiographyMentorChange), (14, TrainingLine.BiographyConflict),
        (3, TrainingLine.BiographyDispute), (9, TrainingLine.BiographyRunaway),
        (12, TrainingLine.BiographyTravel), (11, TrainingLine.BiographyHome), (4, TrainingLine.BiographyIllness)
    ];

    private static string Biography(StrategySnapshot view, WorldMessageContext context, TextCatalog texts,
        DecisionPresentations content, TraineeGraduate g)
    {
        var gain = Gain(g.Initial, g.Final);
        string focus = g.Proficiencies.Sum() >= 1500 ? "兵法" : Abilities.MaxBy(a => a.Read(gain)).Name;
        string army = g.CountryTitleId is int title
            ? texts.Resolve(view.Information.CountryTitles.Single(t => t.Id == title).NameKey)
            : Person(view, texts, g.RulerId);
        Dictionary<string, MessageBinding> values = new()
        {
            ["discoverer"] = ProgressMessageProducer.Person(g.DiscovererId),
            ["mentor"] = ProgressMessageProducer.Person(g.MentorId),
            ["focus"] = new(0, focus), ["army"] = new(0, army), ["year"] = MessageBinding.Year(g.Date.Year)
        };
        string Render(TrainingLine line) => ProgressMessageProducer.Produce(content.Shared[TrainingMessages.Key(line)],
            context, texts, values, _ => 0).Message.BbCode;
        var episode = BiographyEvents.FirstOrDefault(e => g.History.Contains(e.Event));
        return Render(TrainingLine.BiographyDiscovery) + Render(TrainingLine.BiographyStudy) +
            (episode.Event == 0 ? "" : Render(episode.Line)) + Render(TrainingLine.BiographyService);
    }

    internal static string OptionTitle(TrainingChoice choice, int index) =>
        choice == TrainingChoice.Policy ? Policies[index] : Lessons[index];

    internal static string Prompt(TrainingReport t, TrainingPrompt prompt) => prompt.Choice switch
    {
        TrainingChoice.Mentor when prompt.ChangingEvent == 6 => $"{t.Name}获准更换导师，改拜何人为师？",
        TrainingChoice.Mentor when prompt.ChangingEvent == 8 => $"{t.Mentor}请辞。此后由谁教导{t.Name}？",
        TrainingChoice.Mentor when t.Stage == TraineeStage.Waiting => $"{t.Discoverer}举荐{t.Name}。由谁教导？",
        TrainingChoice.Mentor => $"{t.Mentor}已无法授业。{t.Name}改拜何人为师？",
        TrainingChoice.Policy => "严格重在磨练才干，躬亲重在传授兵法，均衡则兼顾两者。",
        _ => $"本旬让{t.Name}研习什么？"
    };
}
