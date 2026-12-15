using San9.Content.Scenarios;

namespace San9.Application.Authoring;

public sealed record ScenarioRuleSource(string Key, string Name, string WhenInherited);

public sealed partial class ScenarioEditorWorkspace
{
    public int SharedDefaultLoyalty => _shared.Definitions.DefaultLoyalty;
    public int SharedFoodExchangeRate => _shared.Definitions.FoodExchangeRate;

    public IReadOnlyList<ScenarioRuleSource> IndependentRules() => RuleOptions().Select(x => x.Source).ToArray();

    /// <summary>Replace only explicitly selected overrides. Validate related groups together before recording one edit.</summary>
    public void SetRuleSources(int? defaultLoyalty, int? foodExchangeRate, IEnumerable<string> inherit)
    {
        if (defaultLoyalty is < 0 or > 255) throw new InvalidDataException("默认忠诚必须介于 0 与 255 之间。");
        if (foodExchangeRate is <= 0) throw new InvalidDataException("初始粮价必须大于 0。");
        var options = RuleOptions().ToDictionary(x => x.Source.Key, StringComparer.Ordinal);
        var next = Document.DefinitionOverrides with
        {
            DefaultLoyalty = defaultLoyalty is int loyalty ? new(loyalty) : null,
            FoodExchangeRate = foodExchangeRate is int price ? new(price) : null
        };
        foreach (string key in inherit.Distinct(StringComparer.Ordinal))
        {
            if (!options.TryGetValue(key, out var option)) throw new InvalidDataException($"本剧本没有独立配置 {key}。");
            next = option.Reset(next);
        }
        if (next == Document.DefinitionOverrides) return;
        ApplyOperation(Document with { DefinitionOverrides = next });
    }

    private sealed record RuleOption(ScenarioRuleSource Source, Func<ScenarioDefinitionsOverrides, ScenarioDefinitionsOverrides> Reset);

    private List<RuleOption> RuleOptions()
    {
        var local = Document.DefinitionOverrides;
        var shared = _shared.Definitions;
        var list = new List<RuleOption>();
        void Add<T>(string key, string name, ContentOverride<T>? value, T baseline,
            Func<ScenarioDefinitionsOverrides, ScenarioDefinitionsOverrides> reset)
        {
            if (value is null) return;
            string changes = EditorChangeSummary.Describe(value.Value, baseline);
            list.Add(new(new(key, name, changes.Length == 0 ? "当前值相同，恢复后跟随共享修改。" : changes), reset));
        }
        // Loyalty and grain price have individual controls, including an explicit value equal to the default.
        Add(nameof(local.Military), "军事规则", local.Military, shared.Military, r => r with { Military = null });
        Add(nameof(local.Information), "资料目录", local.Information, ScenarioInformationCatalog.From(shared.Information), r => r with { Information = null });
        Add(nameof(local.OriginalAi), "电脑策略", local.OriginalAi, shared.OriginalAi, r => r with { OriginalAi = null });
        Add(nameof(local.OfficerGrowth), "武将成长", local.OfficerGrowth, shared.OfficerGrowth, r => r with { OfficerGrowth = null });
        Add(nameof(local.FoodMarket), "粮价变化", local.FoodMarket, shared.FoodMarket, r => r with { FoodMarket = null });
        Add(nameof(local.ImperialCourt), "汉室", local.ImperialCourt, shared.ImperialCourt, r => r with { ImperialCourt = null });
        Add(nameof(local.ImperialSealId), "玉玺", local.ImperialSealId, shared.ImperialSealId, r => r with { ImperialSealId = null });
        Add(nameof(local.ProvinceCountryTitleIds), "州与国号", local.ProvinceCountryTitleIds, shared.ProvinceCountryTitleIds, r => r with { ProvinceCountryTitleIds = null });
        Add(nameof(local.FacilityNameSuffixKeys), "设施名称", local.FacilityNameSuffixKeys, shared.FacilityNameSuffixKeys, r => r with { FacilityNameSuffixKeys = null });
        Add(nameof(local.TacticCourses), "都市兵法教学", local.TacticCourses, shared.TacticCourses, r => r with { TacticCourses = null });
        Add(nameof(local.DomesticPairs), "内政组合", local.DomesticPairs, shared.DomesticPairs, r => r with { DomesticPairs = null });
        Add(nameof(local.SearchEvents), "探索事件", local.SearchEvents, shared.SearchEvents, r => r with { SearchEvents = null });
        Add(nameof(local.PoliticalEvents), "政治事件", local.PoliticalEvents, shared.PoliticalEvents, r => r with { PoliticalEvents = null });
        Add(nameof(local.HanzhongKing), "汉中王", local.HanzhongKing, shared.HanzhongKing, r => r with { HanzhongKing = null });
        Add(nameof(local.FiveTigers), "五虎上将", local.FiveTigers, shared.FiveTigers, r => r with { FiveTigers = null });
        Add(nameof(local.ExpeditionMemorial), "出师表", local.ExpeditionMemorial, shared.ExpeditionMemorial, r => r with { ExpeditionMemorial = null });
        Add(nameof(local.SunMarriage), "孙刘联姻", local.SunMarriage, shared.SunMarriage, r => r with { SunMarriage = null });
        Add(nameof(local.ShanyangGong), "山阳公", local.ShanyangGong, shared.ShanyangGong, r => r with { ShanyangGong = null });
        Add(nameof(local.RedCliffs), "赤壁", local.RedCliffs, shared.RedCliffs, r => r with { RedCliffs = null });
        Add(nameof(local.Guandu), "官渡", local.Guandu, shared.Guandu, r => r with { Guandu = null });
        Add(nameof(local.ChainedPlot), "连环计", local.ChainedPlot, shared.ChainedPlot, r => r with { ChainedPlot = null });
        Add(nameof(local.ThreeVisits), "三顾茅庐", local.ThreeVisits, shared.ThreeVisits, r => r with { ThreeVisits = null });
        Add(nameof(local.QiaoMarriage), "二乔婚事", local.QiaoMarriage, shared.QiaoMarriage, r => r with { QiaoMarriage = null });
        Add(nameof(local.Terminal), "结束条件", local.Terminal, shared.Terminal, r => r with { Terminal = null });
        Add(nameof(local.Ending), "结局", local.Ending, shared.Ending, r => r with { Ending = null });
        return list;
    }
}
