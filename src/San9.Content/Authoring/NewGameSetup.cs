using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Content.Authoring;

public sealed record OfficerPlacement(int OfficerId, int CityId, bool JoinForce);
public enum OfficerShuffle { Off, OriginalSize, EqualSize }
public sealed record OpeningShuffle(bool Territories, OfficerShuffle Officers, ulong Seed, ImmutableArray<int> FixedForceIds)
{
    public static OpeningShuffle None { get; } = new(false, OfficerShuffle.Off, 0, []);
    [JsonIgnore] public bool Enabled => Territories || Officers != OfficerShuffle.Off;
}

public sealed record CreatedForce(int RulerId, int CityId, int? ColorCode = null)
{
    public const int ColorCount = San9.Core.Domain.ForceColors.BuiltInCount;
}

/// <summary>Transient opening draft. Consumed at startup; never retained in a session or save.</summary>
public sealed record NewGameSetup
{
    public OpeningShuffle Shuffle { get; init; } = OpeningShuffle.None;
    [JsonRequired] public ImmutableArray<OfficerPlacement> Placements { get; init; } = [];
    [JsonRequired] public ImmutableArray<CreatedForce> Forces { get; init; } = [];
    public static NewGameSetup Empty { get; } = new();
    public const int MaximumCreatedForces = 8;

    public void Validate()
    {
        if (Shuffle is null || !Enum.IsDefined(Shuffle.Officers) || Shuffle.FixedForceIds.IsDefault ||
            Shuffle.FixedForceIds.Any(id => id < 0) || Shuffle.FixedForceIds.Distinct().Count() != Shuffle.FixedForceIds.Length)
            throw new InvalidDataException("开局重排设置无效。");
        if (Placements.IsDefault || Forces.IsDefault ||
            Placements.Any(p => p is null || p.CityId < 0 || p.OfficerId < 0) || Forces.Any(f => f is null || f.CityId < 0 || f.RulerId < 0) ||
            Placements.Select(p => p.OfficerId).Distinct().Count() != Placements.Length ||
            Forces.Length > MaximumCreatedForces || Forces.Select(f => f.RulerId).Distinct().Count() != Forces.Length ||
            Forces.Select(f => f.CityId).Distinct().Count() != Forces.Length)
            throw new InvalidDataException("开局部署资料无效。");
        if (Forces.Any(f => Placements.Any(p => p.OfficerId == f.RulerId)))
            throw new InvalidDataException("新势力君主与部署人物重复，或人物不在本次人物库中。");
        if (Forces.Any(f => f.ColorCode is int color && !San9.Core.Domain.ForceColors.IsSelectable(color)))
            throw new InvalidDataException("新势力颜色无效。");
    }
}
