using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Application.Authoring;

/// <summary>The board is independent of source slots. Array order is the order of deployed members.</summary>
public static class FormationLayout
{
    public static int Columns(FormationRule rule) => Math.Max(rule.TravelMode == TravelMode.Water ? 5 : 3,
        rule.Positions.Select(p => p.Column == int.MaxValue ? int.MaxValue : p.Column + 1).DefaultIfEmpty().Max());

    public static bool CanArrange(FormationRule rule) => Columns(rule) <= 5 &&
        rule.Positions.All(p => p.IsValid) && rule.Positions.Distinct().Count() == rule.Positions.Length;

    public static void ValidateChange(FormationRule current, FormationRule next)
    {
        if (next.Positions.IsDefault) throw new InvalidDataException("缺少阵位数据。");
        if (next.OfficerCapacity == current.OfficerCapacity && next.Positions.SequenceEqual(current.Positions)) return;
        if (next.OfficerCapacity <= 0 || next.OfficerCapacity != next.Positions.Length)
            throw new InvalidDataException("武将上限须为正数且与阵位数一致。");
        if (!CanArrange(next)) throw new InvalidDataException("阵位须在前、中、后三排的五列内，且不能重叠。");
    }

    public static FormationRule Resize(FormationRule rule, int size)
    {
        int width = Columns(rule);
        if (!CanArrange(rule) || size < 1 || size > width * 3) throw new InvalidDataException("武将数量超出当前阵位范围。");
        if (size == rule.OfficerCapacity && size == rule.Positions.Length) return rule;
        var positions = rule.Positions.Take(size).ToList();
        var columns = Enumerable.Range(0, width).OrderBy(c => Math.Abs(c * 2 - width + 1)).ToArray();
        foreach (var rank in new[] { BattleRank.Middle, BattleRank.Front, BattleRank.Rear })
        foreach (int column in columns)
        {
            var next = new FormationPosition(column, rank);
            if (positions.Count < size && !positions.Contains(next)) positions.Add(next);
        }
        return rule with { OfficerCapacity = size, Positions = [.. positions] };
    }

    public static FormationRule Move(FormationRule rule, int index, FormationPosition destination)
    {
        if (!CanArrange(rule) || (uint)index >= rule.Positions.Length || !destination.IsValid || destination.Column >= Columns(rule))
            throw new InvalidDataException("请选择当前范围内的阵位。");
        var positions = rule.Positions;
        int occupied = positions.IndexOf(destination);
        if (occupied == index) return rule;
        if (occupied >= 0) positions = positions.SetItem(occupied, positions[index]);
        return rule with { Positions = positions.SetItem(index, destination) };
    }

    public static FormationRule Flip(FormationRule rule, bool horizontal)
    {
        if (!CanArrange(rule)) throw new InvalidDataException("无法翻转当前阵位。");
        int width = Columns(rule);
        var positions = rule.Positions.Select(p => horizontal
            ? p with { Column = width - 1 - p.Column }
            : p with { Rank = (BattleRank)(2 - p.Row) }).ToImmutableArray();
        return positions.SequenceEqual(rule.Positions) ? rule : rule with { Positions = positions };
    }
}
