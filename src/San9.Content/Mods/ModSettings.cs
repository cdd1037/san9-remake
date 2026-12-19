using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using San9.Content.Packages;

namespace San9.Content.Mods;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ModSetting(string Type, string Label, JsonElement Default)
{
    public string Group { get; init; } = "";
    public string Description { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal? Min { get; init; }
    public decimal? Max { get; init; }
    public decimal Step { get; init; } = 1;
    public string[] Options { get; init; } = [];
    public int MaxLength { get; init; } = 256;

    internal void Validate(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) || string.IsNullOrWhiteSpace(Label))
            throw new InvalidDataException("参数键和名称不能为空。");
        if (Type is "int" or "number" or "percent")
        {
            bool Valid(decimal value) => value is >= int.MinValue and <= int.MaxValue &&
                decimal.Round(value, Type == "int" ? 0 : 6) == value;
            if (Min is not { } min || Max is not { } max || !Valid(min) || !Valid(max) ||
                !Valid(Step) || Step <= 0 || max <= min || (max - min) % Step != 0)
                throw new InvalidDataException($"{key} 的 min、max、step 无效，范围必须能按步长等分。");
        }
        else if (Min != null || Max != null || Step != 1 || Unit.Length != 0)
            throw new InvalidDataException($"{key} 不是数值参数。");
        if ((Type == "choice") != (Options.Length > 0) || Options.Any(string.IsNullOrWhiteSpace) ||
            Options.Distinct().Count() != Options.Length)
            throw new InvalidDataException($"{key} 的 options 无效。");
        if (MaxLength <= 0 || Type != "text" && MaxLength != 256)
            throw new InvalidDataException($"{key} 的 maxLength 无效。");
        Normalize(key, Default);
    }

    internal JsonElement Normalize(string key, JsonElement value)
    {
        switch (Type)
        {
            case "bool" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return value;
            case "choice" when value.ValueKind == JsonValueKind.String && Options.Contains(value.GetString()):
                return value;
            case "text" when value.ValueKind == JsonValueKind.String:
                string text = value.GetString()!;
                if (!text.Contains('\n') && !text.Contains('\r') && text.EnumerateRunes().Count() <= MaxLength)
                    return value;
                break;
            case "int" or "number" or "percent":
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number) ||
                    number < Min || number > Max || (number - Min) % Step != 0)
                    throw new InvalidDataException($"{key} 必须在 {Min} 至 {Max} 之间，步长为 {Step}。");
                // Emit one numeric representation, including for integer consumers of JsonElement.
                return JsonElement.Parse(number.ToString("0.######", CultureInfo.InvariantCulture));
        }
        throw new InvalidDataException($"{key} 不符合参数类型或取值限制（{Type}）。");
    }
}

public static class ModSettings
{
    internal const string FileName = "settings.schema.json";
    private static readonly JsonSerializerOptions Options = new(PackageFiles.JsonOptions) { AllowDuplicateProperties = false };

    internal static Dictionary<string, ModSetting> Load(string directory)
    {
        string file = Path.Combine(directory, FileName);
        if (!File.Exists(file)) return [];
        try
        {
            var schema = JsonSerializer.Deserialize<Dictionary<string, ModSetting>>(File.ReadAllBytes(file), Options);
            if (schema is not { Count: > 0 }) throw new InvalidDataException("至少需要一个参数。");
            ContentStructure.Validate(schema);
            foreach (var (key, field) in schema) field.Validate(key);
            return schema;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            throw new InvalidDataException($"{file}：{e.Message}", e);
        }
    }

    public static void SetOverride(Dictionary<string, Dictionary<string, JsonElement>> settings,
        InstalledMod mod, string key, JsonElement value)
    {
        string id = mod.Manifest.Id;
        if (JsonElement.DeepEquals(value, mod.Schema[key].Default))
        {
            if (settings.TryGetValue(id, out var saved) && saved.Remove(key) && saved.Count == 0)
                settings.Remove(id);
            return;
        }
        if (!settings.TryGetValue(id, out var values)) settings[id] = values = [];
        values[key] = value;
    }

    public static Dictionary<string, JsonElement> Resolve(InstalledMod mod, Dictionary<string, JsonElement>? overrides)
    {
        try
        {
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (overrides is not null)
                foreach (string key in overrides.Keys)
                    if (!mod.Schema.ContainsKey(key)) throw new InvalidDataException($"未声明参数 {key}。");
            foreach (var (key, field) in mod.Schema)
            {
                var value = overrides is not null && overrides.TryGetValue(key, out var saved) ? saved : field.Default;
                values.Add(key, field.Normalize(key, value));
            }
            return values;
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"模组 {mod.Manifest.Id} 参数无效：{error.Message}请检查设置或恢复默认值。", error);
        }
    }
}
