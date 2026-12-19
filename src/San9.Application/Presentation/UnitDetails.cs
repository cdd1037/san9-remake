using System.Collections.Immutable;
using San9.Application.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Presentation;

public sealed record FormationMemberView(int OfficerId, string Name, string Tactic, FormationSlot? Position, bool IsCommander)
{
    public string HoverText { get; init; } = "";
    public bool TacticAvailable { get; init; } = true;
}
public sealed record FormationBoardData(FormationPresentation? Presentation, IReadOnlyList<FormationMemberView> Members)
{
    internal static ImmutableArray<FormationSlot> SlotsFor(FormationRule rule) =>
        !rule.Positions.IsEmpty
            ? rule.Positions.Select(p => new FormationSlot(p.Column, p.Row)).ToImmutableArray()
            : Enumerable.Range(0, rule.OfficerCapacity).Select(i => new FormationSlot(i, 1)).ToImmutableArray();

    public static FormationPresentation Layout(FormationPresentation? presentation, FormationRule rule)
    {
        if (presentation is { Slots.IsEmpty: false, PatternKey: null }) return presentation;
        var slots = SlotsFor(rule);
        int columns = Math.Max(FormationLayout.Columns(rule), rule.Positions.IsEmpty ? slots.Length : 0);
        return new(columns, 3, slots, 0, 0, null, null) { PatternKey = presentation?.PatternKey };
    }
}
public sealed record UnitDetailData(int Id, string Name, string Condition, string Force, string Home,
    string Soldiers, string Wounded, string Morale, string Formation, string Ship,
    IReadOnlyList<InformationField> Orders, CatalogCell[] Land, CatalogCell[] Water,
    FormationBoardData Board, FormationPresentation? LandVision, FormationPresentation? WaterVision,
    IReadOnlyList<int> OfficerIds);

public static class UnitDetails
{
    public static UnitDetailData Read(StrategySnapshot view, MilitaryRulebook? rules, TextCatalog texts, int id)
    {
        var unit = view.World.Units.Single(u => u.Id == id && UnitCatalog.IsListed(u));
        var members = view.Officers.Where(o => o.UnitId == id && o.IsServing && o.OwnerId == unit.OwnerId).ToArray();
        string Person(int person) => texts.Resolve(view.Officers.Single(o => o.Id == person).NameKey);
        var land = view.Information.Formations.FirstOrDefault(f => f.Id == unit.FormationId);
        var board = land?.Presentation;
        // A supplied ship illustration can intentionally have no highlighted slots.
        if ((board?.BackgroundRole is null || board.PatternKey is not null) && unit.FormationId is int formationId &&
            rules?.Formations.TryGetValue(formationId, out var rule) == true)
            board = FormationBoardData.Layout(board, rule);
        int? navalId = unit.NavalFormationId ?? (unit.FormationId is int primary && rules?.Formations[primary].TravelMode == TravelMode.Water ? primary : null);
        var water = view.Information.Formations.FirstOrDefault(f => f.Id == navalId);
        string force = texts.Resolve(view.Forces.Single(f => f.Id == unit.OwnerId).NameKey);
        var command = new OfficerCommands(view, texts).ReadUnit(unit, view.PlayerForceId);
        string Policy(string value) => unit.OwnerId == view.PlayerForceId ? value : "＊＊＊";
        var boardMembers = members.OrderByDescending(o => o.Id == unit.CommanderId).ThenBy(o => o.Id).Select(o =>
        {
            var person = view.World.Officers.Single(p => p.Id == o.Id);
            var tactic = UnitTacticDisplay.Read(view, rules, texts, unit, person, view.PlayerForceId);
            return new FormationMemberView(o.Id, texts.Resolve(o.NameKey), tactic.Text == "＊＊" ? "＊＊＊" : tactic.Text.Length == 0 ? "—" : tactic.Text,
                unit.MemberPositions.TryGetValue(o.Id, out var position) ? new(position.Column, position.Row) : null,
                o.Id == unit.CommanderId)
            {
                TacticAvailable = !tactic.IsUnavailable
            };
        }).ToArray();
        var commander = view.World.Officers.FirstOrDefault(o => o.Id == unit.CommanderId);
        var owner = view.World.Forces.Single(f => f.Id == unit.OwnerId);
        uint? capacity = commander is null ? null : CommanderCapacity.Read(owner, commander, view.Rules.Governance);
        return new(id, (unit.CommanderId is int leader ? Person(leader) : force) + "队", UnitCatalog.Condition(view, unit), force,
            view.Settlements.FirstOrDefault(s => s.Id == unit.ServicePlaceId)?.ResolveName(texts) ?? "无",
            capacity is uint max ? $"{unit.Soldiers}/{max}" : unit.Soldiers.ToString(), unit.Wounded.ToString(), unit.Morale.ToString(),
            land is null ? "—" : land.Name, water is null ? "—" : water.Name,
            [new("命令", command.Order.Text), new("目标", command.Target.Text), new("敌接近时", Policy(unit.Policies.AttackApproachingEnemies ? "攻击" : "无视")),
             new("自主撤退", Policy(unit.Policies.AutonomousRetreat ? "许可" : "不许可")), new("追击", Policy(unit.Policies.Pursue ? "许可" : "不许可")),
             new("事后命令", Policy(unit.Policies.AttackAfterAction ? "攻击" : "撤退"))],
            UnitCombatPreview.Read(unit, members, rules, false), UnitCombatPreview.Read(unit, members, rules, true),
            new(board, boardMembers), land?.Presentation, water?.Presentation,
            view.Officers.Where(o => o.UnitId == id).Select(o => o.Id).ToArray());
    }
}
