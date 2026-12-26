using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public sealed partial class ScenarioEditorWorkspace
{
    public void RestoreSharedCity(int id)
    {
        var place = Document.Settlements.Single(s => s.Id == id && s.Kind == SettlementKind.City);
        if (!_cities.ContainsKey(id)) throw new InvalidDataException("此都市没有共享资料。");
        var inherited = place with { SoldierCapacity = null, MaxDurability = null, MaxCommerce = null,
            MaxCultivation = null, MerchantPresenceChance = null };
        ValidateSettlementEdit(id, inherited.Compile(_cities));
        Update(Document with
        {
            Settlements = Document.Settlements.Select(s => s.Id == id ? inherited : s).ToArray(),
            MilitaryPlaces = Document.MilitaryPlaces.Select(p => p.Id == id ? p with { EnabledTacticIds = null } : p).ToImmutableArray()
        });
    }

    public void SetCityTactic(int id, int tacticId, bool enabled)
    {
        var city = _cities[id];
        var place = Document.MilitaryPlaces.Single(p => p.Id == id);
        var current = place.EnabledTacticIds ?? city.EnabledTacticIds;
        if (current.Contains(tacticId) == enabled) return;
        var changed = enabled ? current.Add(tacticId).Sort() : current.Remove(tacticId);
        Update(Document with { MilitaryPlaces = Document.MilitaryPlaces.Replace(place,
            place with { EnabledTacticIds = changed.SequenceEqual(city.EnabledTacticIds) ? null : changed }) });
    }

    public void EditSettlement(int id, Func<SettlementInitialState, SettlementInitialState> change)
    {
        var place = change(Settlement(id));
        ValidateSettlementEdit(id, place);
        Update(WithSettlement(place));
    }

    private static void ValidateSettlementEdit(int id, SettlementInitialState place)
    {
        if (place.Id != id || place.SoldierCapacity is 0 or > 500000 || place.MaxDurability < 1 ||
            place.MaxCommerce is < 0 or > 2500 || place.MaxCultivation is < 0 or > 4000)
            throw new InvalidDataException("据点身份或上限无效。");
        if (place.SoldierCapacity < place.Soldiers || place.MaxDurability < place.Durability ||
            place.MaxCommerce < place.Commerce || place.MaxCultivation < place.Cultivation)
            throw new InvalidDataException("据点上限不能低于当前值。");
        if (place.MerchantPresenceChance is < 0 or > 100 || place.Kind != SettlementKind.City && place.MerchantPresenceChance != 0)
            throw new InvalidDataException("仅都市可设置商人出现概率，范围为 0 至 100。");
    }

    public SettlementInitialState SetSettlementSoldiers(int id, uint soldiers)
    {
        var place = Settlement(id);
        var updated = WithSoldiers(place, soldiers);
        Update(WithSettlement(updated));
        return updated;
    }

    private static SettlementInitialState WithSoldiers(SettlementInitialState place, uint soldiers)
    {
        if (soldiers > place.SoldierCapacity) throw new InvalidDataException("兵力不能超过据点上限。");
        return place with { Soldiers = soldiers, Morale = soldiers == 0 ? 0 : place.Soldiers == 0 ? 70 : place.Morale };
    }

    public void SetSettlementMorale(int id, int morale)
    {
        var place = Settlement(id);
        if (morale is < 0 or > 100 || place.Soldiers == 0 && morale != 0)
            throw new InvalidDataException("士气须介于 0 与 100 之间，兵力为零时士气须为零。");
        Update(WithSettlement(place with { Morale = morale }));
    }

    public void SetSettlementDormancy(int id, bool dormant)
    {
        var place = Settlement(id);
        ApplyOperation(WithSettlement(place with { IsDormant = dormant }));
    }

    private ScenarioDocument WithSettlement(SettlementInitialState place) => Document with
    { Settlements = Document.Settlements.Select(s => s.Id == place.Id ? ScenarioSettlement.From(place, SharedCity(place.Id), s) : s).ToArray() };

    public IEnumerable<SettlementInitialState> OfficerResidences(int id, int? owner)
    {
        var officer = Document.Officers.Single(o => o.Id == id);
        return Settlements.Where(s => (officer.IsDormant || !s.IsDormant) &&
            (officer.Status > OfficerStatus.Serving || s.OwnerId == owner));
    }

    public void SetOfficerSettlement(int id, int? settlementId) => EditPlacement(id, o => o with
    { SettlementId = settlementId, RegionId = settlementId is not null ? null : o.RegionId });

    public void SetOfficerRegion(int id, int? regionId) => EditPlacement(id, o => o with
    { RegionId = regionId, SettlementId = regionId is not null ? null : o.SettlementId });

    public void SetOfficerDormancy(int id, bool dormant) => EditPlacement(id, o => o with { IsDormant = dormant });

    public void SetOfficerAffiliation(int id, int? owner, int? residence = null)
    {
        var officer = Document.Officers.Single(o => o.Id == id);
        if (owner == officer.OwnerId) return;
        if (Document.Forces.Any(f => f.LeaderId == id || f.AdviserId == id) || Document.Information.Corps.Any(c => c.LeaderId == id))
            throw new InvalidDataException($"「{OfficerName(id)}」仍担任君主、军师或军团长，请先在所属势力调整任职。");
        if (officer.UnitId is not null)
            throw new InvalidDataException("请先在「完整初始状态」中调整武将所属部队。");
        var revised = officer with { OwnerId = owner, OfficeId = null, IsCommander = false };
        if (officer.Status <= OfficerStatus.Serving)
        {
            if (owner is null) revised = revised with { Status = OfficerStatus.Free, StatusStartYear = Document.Year };
            else
            {
                if (residence is not int site || !OfficerResidences(id, owner).Any(s => s.Id == site && s.CanHostPersons))
                    throw new InvalidDataException("请选择新势力可安置武将的据点。");
                revised = revised with { SettlementId = site, RegionId = null };
            }
        }
        ApplyOperation(WithOfficer(revised));
    }

    public void SetOfficerStatus(int id, OfficerStatus status)
    {
        var officer = Document.Officers.Single(o => o.Id == id);
        if (status == officer.Status) return;
        var force = Document.Forces.SingleOrDefault(f => f.Id == officer.OwnerId);
        bool isLeader = force?.LeaderId == id;
        if (status == OfficerStatus.Ruler && !isLeader || isLeader && status is not (OfficerStatus.Ruler or OfficerStatus.Captive) ||
            status == OfficerStatus.Strategist && force?.AdviserId != id)
            throw new InvalidDataException("请在「势力」页任命君主或军师。更换君主前须选定继任者。");
        if (status > OfficerStatus.Serving && Document.Information.Corps.Any(c => c.LeaderId == id &&
            !(c.IsRoot && isLeader && status == OfficerStatus.Captive)))
            throw new InvalidDataException($"「{OfficerName(id)}」仍担任军团长，请先调整军团任职。");
        var revised = officer with { Status = status, StatusStartYear = Document.Year };
        if (status == OfficerStatus.Free) revised = revised with { OwnerId = null, OfficeId = null, IsCommander = false };
        var candidate = WithOfficer(revised);
        if (force is { AdviserId: int adviser } && adviser == id && status != OfficerStatus.Strategist)
            candidate = candidate with { Forces = candidate.Forces.Select(f => f.Id == force.Id ? f with { AdviserId = null } : f).ToArray() };
        ApplyOperation(candidate);
    }

    private void EditPlacement(int id, Func<ScenarioOfficerState, ScenarioOfficerState> change)
    {
        var officer = Document.Officers.Single(o => o.Id == id);
        var revised = change(officer);
        if (revised == officer) return;
        if (officer.UnitId is not null && (revised.SettlementId is not null || revised.RegionId is not null || revised.IsDormant))
            throw new InvalidDataException("请先在「完整初始状态」中调整武将所属部队。");
        ApplyOperation(WithOfficer(revised));
    }

    private ScenarioDocument WithOfficer(ScenarioOfficerState officer) => Document with
    { Officers = Document.Officers.Select(o => o.Id == officer.Id ? officer : o).ToArray() };
}
