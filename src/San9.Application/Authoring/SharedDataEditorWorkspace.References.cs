using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public sealed partial class SharedDataEditorWorkspace
{
    // References have a direction and a role. An adaptation is never evidence of a deployment requirement.
    private readonly record struct Subject(DefinitionKind Kind, int Id)
    {
        public string Page => Kind switch
        {
            DefinitionKind.Formation => "阵形", DefinitionKind.Tactic => "兵法", DefinitionKind.Officer => "武将",
            DefinitionKind.Office => "官职", DefinitionKind.Rank => "爵位", DefinitionKind.Treasure => "宝物",
            _ => throw new ArgumentOutOfRangeException(nameof(Kind))
        };
    }

    public async Task<IReadOnlyList<EditorEntry>> RelatedEntriesAsync(DefinitionKind kind, int id, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var draft = Definitions;
        var people = OfficerCatalog;
        var subject = new Subject(kind, id);
        var entries = DirectoryEntries().Where(e => e.Id is not null && e.CanOpen).ToDictionary(e => (e.Page, e.Id!.Value));
        if (!entries.ContainsKey((subject.Page, id))) throw new InvalidDataException("该对象已不在当前草稿中。");
        var related = new Dictionary<Subject, List<string>>();
        var results = new List<EditorEntry>();
        void Add(Subject other, string role)
        {
            if (!related.TryGetValue(other, out var roles)) related.Add(other, roles = []);
            if (!roles.Contains(role)) roles.Add(role);
        }
        foreach (var (from, to, role) in CatalogLinks(draft, people.Officers))
        {
            if (from == subject) Add(to, $"引用 · {role}");
            if (to == subject && from != to) Add(from, $"被引用 · {role}");
        }
        foreach (var (key, roles) in related)
        {
            var entry = entries.GetValueOrDefault((key.Page, key.Id)) ??
                new EditorEntry(key.Page, key.Id, "无可编辑目录") { CanOpen = false };
            results.Add(entry with { Detail = string.Join("、", roles) });
        }
        foreach (string usage in RuleUsages(draft, subject).Distinct())
            results.Add(new("规则", null, usage, "共享规则") { CanOpen = false });

        var files = new ContentReadSession(_player);
        var scenarios = kind == DefinitionKind.Officer ? OfficerScenarios() : _scenarios.Where(e =>
            PackageFiles.Resolve(e.Root, e.Manifest.Definitions).Equals(DefinitionPath, StringComparison.OrdinalIgnoreCase));
        foreach (var entry in scenarios)
        {
            var document = await files.ReadScenarioAsync(entry.Root, entry.Manifest, token);
            var uses = ScenarioUsages(document, subject).Distinct().ToArray();
            if (uses.Length > 0)
                results.Add(new("剧本", null, entry.Manifest.Preview?.Title ?? entry.Id,
                    $"{entry.Id} · {string.Join("、", uses)}") { CanOpen = false });
        }
        EnsureCatalogDraft(draft, people, token);
        return results;
    }

    private static IEnumerable<(Subject From, Subject To, string Role)> CatalogLinks(ScenarioDefinitions data, OfficerDefaults[] people)
    {
        foreach (var formation in data.Military?.Formations ?? [])
        {
            var from = new Subject(DefinitionKind.Formation, formation.Id);
            if (formation.RequiredTacticId is int required) yield return (from, new(DefinitionKind.Tactic, required), "出征所需技术");
            if (formation.AutomaticTacticLearningId is int auto) yield return (from, new(DefinitionKind.Tactic, auto), "自动兵法学习");
            if (formation.CaptureTacticLearningId is int capture) yield return (from, new(DefinitionKind.Tactic, capture), "攻占据点学习");
            foreach (int tactic in formation.Tactics?.AutomaticTactics ?? []) yield return (from, new(DefinitionKind.Tactic, tactic), "自动发动");
        }
        foreach (var training in data.Military?.CompanionCombat?.NavalTraining ?? [])
            foreach (int tactic in training.LearnedTacticIds)
                yield return (new(DefinitionKind.Formation, training.FormationId), new(DefinitionKind.Tactic, tactic), "伴侣水军训练");
        foreach (var tactic in data.Military?.Tactics ?? [])
            foreach (int formation in tactic.CompatibleFormations)
                yield return (new(DefinitionKind.Tactic, tactic.Id), new(DefinitionKind.Formation, formation), "兵法适配");
        foreach (var person in people)
        {
            var from = new Subject(DefinitionKind.Officer, person.Id);
            foreach (int tactic in person.LearnedTactics) yield return (from, new(DefinitionKind.Tactic, tactic), "已学兵法");
            if (person.ParentId is int parent) yield return (from, new(DefinitionKind.Officer, parent), "亲代");
            if (person.BloodlineId is int family) yield return (from, new(DefinitionKind.Officer, family), "血缘");
        }
        foreach (var item in data.Information.Treasures)
        {
            var from = new Subject(DefinitionKind.Treasure, item.Id);
            if (item.TacticId is int tactic) yield return (from, new(DefinitionKind.Tactic, tactic), "宝物提供");
            if (item.DefaultPlacement is OfficerTreasurePlacement holder) yield return (from, new(DefinitionKind.Officer, holder.OfficerId), "默认持有人");
            foreach (int owner in item.FavoredOwnerIds) yield return (from, new(DefinitionKind.Officer, owner), "持有人偏好");
        }
        foreach (var office in data.Information.Offices)
            if (office.RequiredRankId is int rank) yield return (new(DefinitionKind.Office, office.Id), new(DefinitionKind.Rank, rank), "任命所需爵位");
    }

    private static IEnumerable<string> RuleUsages(ScenarioDefinitions data, Subject subject)
    {
        var (kind, id) = subject;
        var ai = data.AiPolicy.Military;
        var military = data.Military;
        var presets = military?.CompanionTactics;
        var companion = military?.CompanionCombat;
        if (kind == DefinitionKind.Officer)
        {
            foreach (var reference in RuleReferences(data, "共享规则"))
                if (reference.Id == id && reference.OwnerName != "宝物") yield return reference.Field;
        }
        if (kind == DefinitionKind.Treasure && TreasureReferenceIds(data).Contains(id)) yield return "事件、结局或玉玺规则";
        if (kind == DefinitionKind.Formation && military is not null)
        {
            if (military.BasicNavalFormationId == id) yield return "基础船型";
            if (military.DefaultDeploymentFormationId == id) yield return "默认出征阵形";
            if (military.UnformedFormationId == id) yield return "无阵形状态";
            if (UsesFormation(military.ConstructionFormations, id)) yield return "建设部队";
            if (UsesFormation(military.TransportFormations, id)) yield return "运输部队";
            if (ai.Formations.Values.Contains(id)) yield return "电脑选阵策略";
            if (ai.NavalPriority.Contains(id)) yield return $"电脑选船第 {ai.NavalPriority.IndexOf(id) + 1} 位";
            if (presets?.NavalFallback?.FormationId == id || presets?.SuppressedNavalTactic?.FormationId == id) yield return "伴侣水军预设";
            if (UsesFormation(companion?.LinkBonusExchange, id) || UsesFormation(companion?.SnipingBonusExchange, id)) yield return "伴侣阵形加成交换";
            if (companion?.SiegeTowerFormationIds.Contains(id) == true || companion?.SiegeProficiency?.FormationIds.Contains(id) == true)
                yield return "伴侣攻城规则";
        }
        if (kind == DefinitionKind.Tactic)
        {
            if (ai.HarborReliefTacticId == id) yield return "电脑港口救援";
            if (presets?.NavalFallback?.FallbackTacticId == id || presets?.NavalFallback?.PreferredTacticId == id ||
                presets?.SuppressedNavalTactic?.TacticId == id) yield return "伴侣水军预设";
            if (companion?.LeaderInspirationTacticId == id) yield return "伴侣主将激励";
            if (data.Trainees?.Curriculum.Contains(id) == true) yield return "小兵培养课程";
            foreach (var city in data.Cities.Where(c => c.EnabledTacticIds.Contains(id))) yield return $"都市 {city.Id} 启用兵法";
            foreach (var course in data.TacticCourses.Where(c => c.TacticId == id)) yield return $"都市 {course.CityId} 兵法课程";
        }
    }

    private IEnumerable<string> ScenarioUsages(ScenarioDocument document, Subject subject)
    {
        var (kind, id) = subject;
        if (kind == DefinitionKind.Tactic)
            foreach (var place in document.MilitaryPlaces.Where(p => p.EnabledTacticIds?.Contains(id) == true))
                yield return $"据点 {place.Id} 启用兵法";
        foreach (var force in document.Forces)
        {
            if (kind == DefinitionKind.Rank && force.RankId == id) yield return $"势力 {force.Id} 爵位";
            if (kind == DefinitionKind.Tactic && force.ProvidedTactics.Contains(id)) yield return $"势力 {force.Id} 提供";
            if (kind == DefinitionKind.Formation && force.FormationGrants.Any(g => g.FormationId == id)) yield return $"势力 {force.Id} 专属阵形";
        }
        foreach (var person in document.Officers)
        {
            if (kind == DefinitionKind.Officer && person.Id == id) yield return "武将安置";
            if (kind == DefinitionKind.Officer && (person.Overrides.ParentId?.Value == id || person.Overrides.BloodlineId?.Value == id))
                yield return $"武将 {Numbers.Officer(person.Id)} 亲属覆盖";
            if (kind == DefinitionKind.Office && person.OfficeId == id) yield return $"武将 {Numbers.Officer(person.Id)} 官职";
            if (kind == DefinitionKind.Tactic && person.EquippedTacticId == id) yield return $"武将 {Numbers.Officer(person.Id)} 装备";
            if (kind == DefinitionKind.Tactic && person.Overrides.LearnedTactics?.Value.Contains(id) == true)
                yield return $"武将 {Numbers.Officer(person.Id)} 已学兵法覆盖";
        }
        if (kind == DefinitionKind.Formation)
            foreach (var unit in document.Units.Where(u => u.FormationId == id || u.NavalFormationId == id)) yield return $"部队 {unit.Id} 初始阵形";
        foreach (var item in document.Information.TreasureStates)
        {
            if (kind == DefinitionKind.Treasure && item.Id == id) yield return "宝物安置";
            if (kind == DefinitionKind.Officer && item.HolderId == id) yield return $"持有宝物 {Numbers.Get(DefinitionKind.Treasure, item.Id)}";
        }
        var local = document.DefinitionOverrides;
        if (kind == DefinitionKind.Tactic && local.Military?.Value?.Tactics.Any(t => t.Id == id) == true) yield return "兵法规则覆盖";
        if (kind == DefinitionKind.Formation && local.Military?.Value?.Formations.Any(f => f.Id == id) == true) yield return "阵形规则覆盖";
        if (local.Information is { Value: var info } && kind switch
        {
            DefinitionKind.Tactic => info.Tactics.Any(t => t.Id == id), DefinitionKind.Formation => info.Formations.Any(f => f.Id == id),
            DefinitionKind.Office => info.Offices.Any(o => o.Id == id), DefinitionKind.Rank => info.Ranks.Any(r => r.Id == id),
            _ => false
        }) yield return "剧本目录覆盖";
    }
}
