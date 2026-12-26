using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Content.Scenarios;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CityDefaults(int Id, uint SoldierCapacity, int MaxDurability,
    [property: JsonRequired] int MaxCommerce, [property: JsonRequired] int MaxCultivation,
    [property: JsonRequired] int MerchantPresenceChance, [property: JsonRequired] ImmutableArray<int> EnabledTacticIds)
{
    public static ImmutableArray<CityDefaults> From(ScenarioInitialState scenario)
    {
        var places = scenario.Military?.Places.ToDictionary(p => p.Id);
        return [.. scenario.Settlements.Where(s => s.Kind == SettlementKind.City).Select(s =>
            new CityDefaults(s.Id, s.SoldierCapacity, s.MaxDurability, s.MaxCommerce, s.MaxCultivation,
                s.MerchantPresenceChance, places?.GetValueOrDefault(s.Id)?.EnabledTacticIds ?? []))];
    }

    public void Validate()
    {
        if (Id < 0 || SoldierCapacity is 0 or > 500000 || MaxDurability < 1 || MaxCommerce is < 0 or > 2500 ||
            MaxCultivation is < 0 or > 4000 || MerchantPresenceChance is < 0 or > 100 || EnabledTacticIds.IsDefault ||
            EnabledTacticIds.Any(id => id < 0) || EnabledTacticIds.Distinct().Count() != EnabledTacticIds.Length)
            throw new InvalidDataException($"都市 {Id} 的上限、商人出现概率或兵法配置无效。");
    }

    public static Dictionary<int, CityDefaults> Index(ImmutableArray<CityDefaults> cities)
    {
        var index = new Dictionary<int, CityDefaults>();
        foreach (var city in cities)
        {
            city.Validate();
            if (!index.TryAdd(city.Id, city)) throw new InvalidDataException($"共享都市 {city.Id} 重复。");
        }
        return index;
    }
}

// Omitted limits inherit by city ID. Facilities and additional cities carry their own values.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScenarioSettlement(int Id, string NameKey, int? OwnerId, int X, int Y,
    uint Soldiers, int Durability, int Morale, string[] Icons)
{
    [JsonIgnore] public MapCell Cell => new(X, Y);
    [JsonRequired] public bool IsDormant { get; init; }
    public bool UseRegionalFacilityName { get; init; }
    [JsonRequired] public uint Wounded { get; init; }
    [JsonRequired] public bool ConsumesFood { get; init; }
    [JsonRequired] public bool CanHostPersons { get; init; }
    [JsonRequired] public SettlementKind Kind { get; init; }
    [JsonRequired] public int Appearance { get; init; }
    [JsonRequired] public int? CorpsId { get; init; }
    [JsonRequired] public bool IsFacilityListEntry { get; init; }
    [JsonRequired] public int PublicOrder { get; init; }
    [JsonRequired] public int Commerce { get; init; }
    [JsonRequired] public int Cultivation { get; init; }
    [JsonRequired] public uint Population { get; init; }
    [JsonRequired] public uint DraftPopulation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public uint? SoldierCapacity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaxDurability { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaxCommerce { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaxCultivation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MerchantPresenceChance { get; init; }

    public static ScenarioSettlement From(SettlementInitialState s, CityDefaults? city, ScenarioSettlement? previous = null)
    {
        if (s.Kind != SettlementKind.City) city = null;
        // Preserve explicit equal values on unrelated edits. Returning a changed field to its default clears it.
        static T? Override<T>(T value, T? baseline, T? prior) where T : struct, IEquatable<T> =>
            baseline is { } shared && value.Equals(shared) && !(prior is { } old && value.Equals(old)) ? null : value;
        return new(s.Id, s.NameKey, s.OwnerId, s.X, s.Y, s.Soldiers, s.Durability, s.Morale, s.Icons)
        {
            IsDormant = s.IsDormant, UseRegionalFacilityName = s.UseRegionalFacilityName, Wounded = s.Wounded,
            ConsumesFood = s.ConsumesFood, CanHostPersons = s.CanHostPersons, Kind = s.Kind, Appearance = s.Appearance,
            CorpsId = s.CorpsId, IsFacilityListEntry = s.IsFacilityListEntry, PublicOrder = s.PublicOrder,
            Commerce = s.Commerce, Cultivation = s.Cultivation, Population = s.Population, DraftPopulation = s.DraftPopulation,
            SoldierCapacity = Override(s.SoldierCapacity, city?.SoldierCapacity, previous?.SoldierCapacity),
            MaxDurability = Override(s.MaxDurability, city?.MaxDurability, previous?.MaxDurability),
            MaxCommerce = Override(s.MaxCommerce, city?.MaxCommerce, previous?.MaxCommerce),
            MaxCultivation = Override(s.MaxCultivation, city?.MaxCultivation, previous?.MaxCultivation),
            MerchantPresenceChance = Override(s.MerchantPresenceChance, city?.MerchantPresenceChance, previous?.MerchantPresenceChance)
        };
    }

    public SettlementInitialState Compile(IReadOnlyDictionary<int, CityDefaults> cities)
    {
        var city = Kind == SettlementKind.City ? cities.GetValueOrDefault(Id) : null;
        InvalidDataException Missing(string field) => new($"据点 {Id} 缺少 {field}，且没有可继承的都市资料。");
        return new(Id, NameKey, OwnerId, X, Y, Soldiers, Durability,
            MaxDurability ?? city?.MaxDurability ?? throw Missing(nameof(MaxDurability)), Morale, Icons)
        {
            IsDormant = IsDormant, UseRegionalFacilityName = UseRegionalFacilityName, Wounded = Wounded,
            ConsumesFood = ConsumesFood, CanHostPersons = CanHostPersons, Kind = Kind, Appearance = Appearance,
            CorpsId = CorpsId, IsFacilityListEntry = IsFacilityListEntry, PublicOrder = PublicOrder,
            Commerce = Commerce, Cultivation = Cultivation, Population = Population, DraftPopulation = DraftPopulation,
            SoldierCapacity = SoldierCapacity ?? city?.SoldierCapacity ?? throw Missing(nameof(SoldierCapacity)),
            MaxCommerce = MaxCommerce ?? city?.MaxCommerce ?? throw Missing(nameof(MaxCommerce)),
            MaxCultivation = MaxCultivation ?? city?.MaxCultivation ?? throw Missing(nameof(MaxCultivation)),
            MerchantPresenceChance = MerchantPresenceChance ?? city?.MerchantPresenceChance ?? throw Missing(nameof(MerchantPresenceChance))
        };
    }
}
