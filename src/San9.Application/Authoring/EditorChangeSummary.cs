using System.Text.Json;
using San9.Content.Packages;

namespace San9.Application.Authoring;

/// <summary>Explain the stored changes, including overrides, without providing an editable JSON view.</summary>
internal static class EditorChangeSummary
{
    public static string Join(params string[] changes) => string.Join("　", changes.Where(s => s.Length != 0));

    public static string Describe<T>(this EditorNumbers numbers, T before, T after)
    {
        if (ReferenceEquals(before, after)) return "";
        var options = ScenarioContentFiles.DataJsonOptions;
        var changes = new List<string>();
        Compare("", JsonSerializer.SerializeToElement(before, options), JsonSerializer.SerializeToElement(after, options));
        return string.Join("　", changes);

        void Compare(string key, JsonElement old, JsonElement current, string group = "")
        {
            if (old.ValueKind != JsonValueKind.Undefined && current.ValueKind != JsonValueKind.Undefined &&
                JsonElement.DeepEquals(old, current)) return;
            string label = group + Label(key);
            if (old.ValueKind == JsonValueKind.Array && current.ValueKind == JsonValueKind.Array)
            {
                if (key == "positions")
                {
                    for (int i = 0; i < Math.Max(old.GetArrayLength(), current.GetArrayLength()); i++)
                    {
                        string from = Position(old, i), to = Position(current, i);
                        if (from != to) changes.Add($"{label} {i + 1}　{from} → {to}");
                    }
                    return;
                }
                if (Index(numbers, key, old) is { } prior && Index(numbers, key, current) is { } next)
                {
                    foreach (var (id, row) in prior)
                        if (next.TryGetValue(id, out var edited)) Compare(key, row, edited, $"{label} {id} ");
                        else changes.Add($"{label} {id} 已移除");
                    foreach (string id in next.Keys.Except(prior.Keys)) changes.Add($"{label} {id} 已添加");
                    if (!prior.Keys.Where(next.ContainsKey).SequenceEqual(next.Keys.Where(prior.ContainsKey)))
                        changes.Add($"{label}顺序调整");
                    return;
                }
                if (key is "compatibleFormations" or "learnedTactics" or "providedTactics" or "enabledTacticIds" or "automaticTactics"
                    or "favoredOwnerIds" or "navalTraining" or "learnedTacticIds" or "masteredCategories")
                {
                    var initial = old.EnumerateArray().Select(v => Display(numbers, key, v)).ToArray();
                    var updated = current.EnumerateArray().Select(v => Display(numbers, key, v)).ToArray();
                    string moved = string.Join(" ", updated.Except(initial).Select(v => "+" + v).Concat(initial.Except(updated).Select(v => "−" + v)));
                    changes.Add($"{label} {(moved.Length == 0 ? "顺序调整" : moved)}");
                    return;
                }
            }
            if (old.ValueKind == JsonValueKind.Object && current.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in old.EnumerateObject())
                {
                    current.TryGetProperty(field.Name, out var value);
                    Compare(field.Name == "value" && key != "relations" ? key : field.Name, field.Value, value, group);
                }
                foreach (var field in current.EnumerateObject())
                    if (!old.TryGetProperty(field.Name, out _)) Compare(field.Name, default, field.Value, group);
                return;
            }
            string left = Display(numbers, key, old), right = Display(numbers, key, current);
            changes.Add(left != right ? $"{label} {left} → {right}" : $"{label}已更改");
        }
    }

    private static string Position(JsonElement rows, int index)
    {
        if (index >= rows.GetArrayLength()) return "无";
        var row = rows[index];
        string rank = row.GetProperty("rank").GetInt32() switch { 0 => "前排", 1 => "中排", 2 => "后排", _ => "未知排" };
        return $"{rank}第{row.GetProperty("column").GetInt64() + 1}列";
    }

    private static Dictionary<string, JsonElement>? Index(EditorNumbers numbers, string key, JsonElement rows)
    {
        var result = new Dictionary<string, JsonElement>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) return null;
            string id;
            if (row.TryGetProperty(key is "formationGrants" or "navalTraining" ? "formationId" : "id", out var value))
                id = "#" + Display(numbers, key, value);
            else if (row.TryGetProperty("firstId", out var first) && row.TryGetProperty("secondId", out var second))
                id = $"#{Display(numbers, key, first)} 与 #{Display(numbers, key, second)}";
            else return null;
            if (!result.TryAdd(id, row)) return null;
        }
        return result;
    }

    private static string Display(EditorNumbers numbers, string key, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int id))
        {
            DefinitionKind? kind = key switch
            {
                "parentId" or "bloodlineId" or "leaderId" or "adviserId" or "officerId" or "holderId" or
                    "favoredOwnerIds" or "pairs" or "officers" => DefinitionKind.Officer,
                "formationId" or "formations" or "formationGrants" or "navalTraining" or "compatibleFormations" => DefinitionKind.Formation,
                "requiredTacticId" or "automaticTacticLearningId" or "captureTacticLearningId" or "tacticId" or
                    "equippedTacticId" or "tactics" or "learnedTactics" or "learnedTacticIds" or "automaticTactics" or "providedTactics" or "enabledTacticIds" => DefinitionKind.Tactic,
                "rankId" or "requiredRankId" or "ranks" => DefinitionKind.Rank,
                "officeId" or "offices" => DefinitionKind.Office,
                "treasureId" or "treasures" or "treasureStates" => DefinitionKind.Treasure,
                _ => null
            };
            if (kind is { } category) return numbers.Get(category, id).ToString();
        }
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("value", out var nested)) return Display(numbers, key, nested);
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() == 0) return "无";
            if (value.GetArrayLength() > 12 || value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object))
                return $"{value.GetArrayLength()} 项";
            return string.Join("、", value.EnumerateArray().Select(v => Display(numbers, key, v)));
        }
        string text = value.ValueKind switch
        {
            JsonValueKind.True => "开", JsonValueKind.False => "关", JsonValueKind.Null => "无",
            JsonValueKind.Undefined => "继承", JsonValueKind.Object => "已设置", _ => value.ToString().ReplaceLineEndings(" ")
        };
        return text.Length == 0 ? "空" : text.Length <= 38 ? text : text[..37] + "…";
    }

    private static string Label(string key) => key switch
    {
        "name" => "名称", "description" => "描述", "title" => "标题", "courtesyName" => "字", "surname" => "姓",
        "portraitKey" => "头像", "biography" => "列传", "flagGlyph" => "旗号", "leadership" => "统率",
        "war" => "武力", "intelligence" => "智力", "politics" => "政治", "learnedTactics" => "已学兵法",
        "tacticProficiencies" => "熟练度", "masteredCategories" => "精通", "appearanceYear" => "登场年",
        "birthYear" => "出生年", "parentId" => "亲代", "bloodlineId" => "血缘", "isFemale" => "女性",
        "personality" => "性格", "ambition" => "野心", "affinity" => "相性", "righteousness" => "义理",
        "tacticLinkBonus" => "连携加成", "ownerId" => "所属势力", "settlementId" => "所在据点",
        "regionId" => "地域", "isDormant" => "休眠", "status" => "身份", "officeId" => "官职",
        "injury" => "伤病", "soldiers" => "兵力", "morale" => "士气", "population" => "人口",
        "publicOrder" => "民心", "commerce" => "商业", "cultivation" => "农业", "durability" => "耐久",
        "merchantPresenceChance" => "商人出现概率", "enabledTacticIds" => "都市兵法与特性",
        "maxCommerce" => "商业上限", "maxCultivation" => "农业上限", "maxDurability" => "耐久上限",
        "draftPopulation" => "预备兵役", "wounded" => "伤兵", "soldierCapacity" => "兵力上限",
        "leaderId" => "君主", "adviserId" => "军师", "rankId" => "爵位", "corpsId" => "军团",
        "trust" => "信望", "providedTactics" => "势力兵法", "formationGrants" => "专属阵形",
        "requiredTacticId" => "出征所需技术", "automaticTacticLearningId" => "自动学习", "captureTacticLearningId" => "攻占学习",
        "automaticTactics" => "自动发动", "compatibleFormations" => "适配阵形", "navalPriority" => "选船顺序",
        "navalTraining" => "水军训练", "travelMode" => "行军方式", "isCommon" => "通用", "deploymentCost" => "出征费用",
        "positions" => "阵位", "movementBudget" => "移动力", "mapAppearanceId" => "部队外观", "power" => "威力",
        "category" => "熟练类别", "selectable" => "可预选", "affectsFacilities" => "作用于设施", "minimumInterval" => "发动间隔",
        "trainingRequirement" => "学习门槛", "effectRadius" => "范围", "targetTerrain" => "目标地形",
        "tacticId" => "兵法", "holderId" or "officerId" => "持有人", "imageKey" => "插画", "favoredOwnerIds" => "偏好持有人",
        "commandCapacity" => "带兵", "salary" => "俸禄", "requiredRankId" => "所需爵位", "precedence" => "排序",
        "governorPriority" => "太守顺序", "requiredTrust" => "所需信望", "loyaltyBonus" => "忠诚加成",
        "year" => "年份", "month" => "月份", "day" => "日", "defensiveTacticChance" => "防御兵法概率",
        "kinshipBonus" => "血缘加成", "tacticProficiencyCap" => "熟练度上限", "pairs" => "连携关系",
        "defaultLoyalty" => "默认忠诚", "foodExchangeRate" => "初始粮价", "officerCapacity" => "武将上限",
        "formations" => "阵形", "tactics" => "兵法", "military" => "军事规则", "information" => "资料目录",
        "facilities" => "设施", "relations" => "关系", "attackRequests" => "委托", "alliance" => "联盟",
        "slots" => "显示阵位", "rows" => "行数", "columns" => "列数", "visionRadius" => "视野范围",
        "visionAngleDegrees" => "视野角度", "backgroundRole" => "阵位背景", "availableRole" => "阵位提示",
        "radius" => "半径", "arcDegrees" => "视角", "radiusCells" => "影响范围", "landTacticBonus" => "陆军兵法加成",
        "isPort" => "港口", "learnedTacticIds" => "训练技术", "bonus" => "加成", "suppressesSiblingBonus" => "兄弟按表",
        "value" => "数值", "corps" => "军团", "settlements" => "据点", "officers" => "武将",
        "forces" => "势力", "offices" => "官职", "ranks" => "爵位", "treasures" => "宝物",
        "" => "配置", _ => key
    };
}
