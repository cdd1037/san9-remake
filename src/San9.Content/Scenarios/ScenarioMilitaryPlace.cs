using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Content.Scenarios;

/// <summary>City tactics inherit independently of facility type defaults. Type defaults are resolved after scenario rule overrides.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ScenarioMilitaryPlace(int Id, WorldPosition Position, int? FacilityTypeId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<int>? EnabledTacticIds = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContentOverride<Footprint>? Footprint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContentOverride<bool>? CanDemolish { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContentOverride<int?>? WoundedRecovery { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContentOverride<CombatProfile?>? Combat { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContentOverride<OrdinaryAttack?>? Attack { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContentOverride<bool>? DestroyedAtZeroDurability { get; init; }

    public static ScenarioMilitaryPlace From(BattlefieldPlace place, IReadOnlyDictionary<int, FacilityRule> facilities, CityDefaults? city = null)
    {
        var type = place.FacilityTypeId is int id ? facilities.GetValueOrDefault(id) : null;
        return new(place.Id, place.Position, place.FacilityTypeId,
            city is not null && city.EnabledTacticIds.SequenceEqual(place.EnabledTacticIds) ? null : place.EnabledTacticIds)
        {
            Footprint = type?.Footprint == place.Footprint ? null : new(place.Footprint),
            CanDemolish = type?.Buildable == place.CanDemolish ? null : new(place.CanDemolish),
            WoundedRecovery = type is not null && type.WoundedRecovery == place.WoundedRecovery ? null : new(place.WoundedRecovery),
            Combat = type is not null && type.Combat == place.Combat ? null : new(place.Combat),
            Attack = type is not null && type.Attack == place.Attack ? null : new(place.Attack),
            DestroyedAtZeroDurability = type?.DestroyedAtZeroDurability == place.DestroyedAtZeroDurability ? null : new(place.DestroyedAtZeroDurability)
        };
    }

    public BattlefieldPlace Compile(IReadOnlyDictionary<int, FacilityRule> facilities, CityDefaults? city = null)
    {
        var type = FacilityTypeId is int id ? facilities.GetValueOrDefault(id)
            ?? throw new InvalidDataException($"Unknown facility type {id} for place {Id}.") : null;
        T Resolve<T>(ContentOverride<T>? change, Func<FacilityRule, T> read) =>
            change is not null ? change.Value : type is not null ? read(type)
                : throw new InvalidDataException($"Place {Id} cannot inherit without a facility type.");
        return new(Id, Position, Resolve(Footprint, f => f.Footprint))
        {
            FacilityTypeId = FacilityTypeId, EnabledTacticIds = EnabledTacticIds ?? city?.EnabledTacticIds
                ?? throw new InvalidDataException($"据点 {Id} 缺少启用兵法。"),
            CanDemolish = Resolve(CanDemolish, f => f.Buildable),
            WoundedRecovery = Resolve(WoundedRecovery, f => f.WoundedRecovery),
            Combat = Resolve(Combat, f => f.Combat),
            Attack = Resolve(Attack, f => f.Attack),
            DestroyedAtZeroDurability = Resolve(DestroyedAtZeroDurability, f => f.DestroyedAtZeroDurability)
        };
    }
}
