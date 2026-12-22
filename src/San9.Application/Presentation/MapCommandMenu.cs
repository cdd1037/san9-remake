using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Presentation;

public sealed record RetreatPreview(string Formation, int Defense, int MarchDefense, int Total = 1, int Changing = 1)
{
    public string Hint(TextCatalog texts) => Total == 1
        ? CommandText.Resolve(texts, "hint.retreat", Formation, Defense, MarchDefense)
        : CommandText.Resolve(texts, "hint.retreat-group", Total, Changing, Formation);
}

public enum MapCommandTone { Blue, Green, Brown }
/// <summary>Presentation-only navigation; leaves deliberately carry no executable command.</summary>
public sealed record MapCommandEntry(string Id, MapCommandTone Tone, IReadOnlyList<MapCommandEntry> Children)
{
    public RetreatPreview? Retreat { get; init; }
    public string? UnavailableReasonKey { get; init; }
    public bool Enabled => UnavailableReasonKey is null;
}

public static class MapCommandMenu
{
    private static MapCommandEntry Group(string id, MapCommandTone tone, params string[] children) =>
        new(id, tone, Array.AsReadOnly(children.Select(id => new MapCommandEntry(id, tone, [])).ToArray()));

    private static readonly MapCommandEntry Facilities = Group("facilities", MapCommandTone.Blue,
        "patrol", "commerce", "cultivate", "repair",
        "recruit", "train", "buy", "sell");
    private static readonly IReadOnlyList<MapCommandEntry> Common = Array.AsReadOnly(new[] {
        Group("military", MapCommandTone.Green, "sortie", "build", "transport"),
        Group("talent", MapCommandTone.Green, "summon", "move", "search", "employ"),
        Group("strategy", MapCommandTone.Green, "alienate", "burn", "seize",
            "rumor", "false-report", "disorder", "inspire", "rescue"),
        Group("diplomacy", MapCommandTone.Green, "gift", "request", "return", "surrender"),
        Group("appointments", MapCommandTone.Brown, "delegate", "strategist", "rank",
            "reward", "bestow", "confiscate", "execute", "exile")
    });
    private static readonly IReadOnlyList<MapCommandEntry> UnitEntries = Array.AsReadOnly(new[] {
        Group("attack", MapCommandTone.Green), Group("march", MapCommandTone.Green)
    });

    public static bool CanOpenSettlement(StrategySnapshot view, int id) =>
        CanOpenSettlement(view, view.World.Settlements.SingleOrDefault(s => s.Id == id));

    private static bool CanOpenSettlement(StrategySnapshot view, SettlementState? place) =>
        view.PlayerForceId is not null && place is not null && !place.IsDormant && !place.IsDestroyed &&
        place.CanHostPersons && place.OwnerId == view.PlayerForceId;

    public static bool CanOpenUnit(StrategySnapshot view, int id) =>
        CanOpenUnit(view, view.World.Units.SingleOrDefault(u => u.Id == id));

    private static bool CanOpenUnit(StrategySnapshot view, UnitState? unit) =>
        unit is not null && UnitCatalog.IsListed(unit) && unit.FormationId is not null &&
        unit.Soldiers > 0 && unit.OwnerId == view.PlayerForceId;

    public static IReadOnlyList<MapCommandEntry> Settlement(StrategySnapshot view, int id)
    {
        var place = view.World.Settlements.SingleOrDefault(s => s.Id == id);
        if (!CanOpenSettlement(view, place)) return [];
        var facilities = Facilities;
        if (place!.Kind != SettlementKind.City)
        {
            bool removable = view.MilitaryRules is {} rules && rules.TryPlace(place, out var definition) && definition.CanDemolish;
            facilities = Facilities with { Children = removable
                ? [.. Facilities.Children.Where(c => c.Id is "repair" or "train"), new("demolish", MapCommandTone.Blue, [])]
                : Facilities.Children.Where(c => c.Id is "repair" or "train").ToArray() };
        }
        var availability = new MapCommandAvailability(view);
        return new[] { facilities }.Concat(Common).Select(group => group with {
            Children = group.Children.Select(entry => entry with {
                UnavailableReasonKey = availability.SettlementReasonKey(id, entry.Id)
            }).ToArray()
        }).ToArray();
    }

    public static IReadOnlyList<MapCommandEntry> Unit(StrategySnapshot view, int id)
    {
        var unit = view.World.Units.SingleOrDefault(u => u.Id == id);
        if (!CanOpenUnit(view, unit)) return [];
        int formation = unit!.FormationId!.Value;
        IReadOnlyList<MapCommandEntry> entries = view.MilitaryRules?.Purpose(formation) switch {
            UnitPurpose.Construction => [UnitEntries.Single(e => e.Id == "march")],
            UnitPurpose.Transport => [Group("redirect-transport", MapCommandTone.Green)],
            _ => UnitEntries
        };
        string? reason = new MapCommandAvailability(view).UnitReasonKey(unit);
        if (reason is not null) return entries.Select(entry => entry with { UnavailableReasonKey = reason }).ToArray();
        if (view.MilitaryRules is not { RetreatFormation: not null } rules ||
            view.RetreatPreview(id)?.FormationId is not int march) return entries;
        string name = view.Information.Formations.FirstOrDefault(f => f.Id == march)?.Name ?? "行军阵";
        var preview = new RetreatPreview(name, rules.Formations[formation].Combat!.Defense, rules.Formations[march].Combat!.Defense);
        return [.. entries, Group("retreat", MapCommandTone.Green) with { Retreat = preview }];
    }

    internal static IReadOnlyList<MapCommandEntry> UnitGroup(IEnumerable<IReadOnlyList<MapCommandEntry>> menus)
    {
        var units = menus.ToArray();
        if (units.Length == 0) return [];
        var common = UnitEntries.Where(command => units.All(menu =>
            menu.Any(entry => entry.Id == command.Id && entry.Enabled))).ToList();
        if (common.Count == UnitEntries.Count)
        {
            var retreats = units.SelectMany(menu => menu).Select(entry => entry.Retreat).OfType<RetreatPreview>().ToArray();
            if (retreats.Length > 0)
                common.Add(Group("retreat", MapCommandTone.Green) with
                { Retreat = retreats[0] with { Total = units.Length, Changing = retreats.Length } });
        }
        return common;
    }
}
