using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Importer.San9PkTc101.Text;

namespace San9.Importer.San9PkTc101.Scenarios;

public static class ScenarioContentCompiler
{
    public static ImmutableArray<FormationGrant> FormationGrants(int? countryTitleId) => countryTitleId is >= 4 and <= 8
        ? [new(countryTitleId.Value + 11, FormationGrantCondition.Barbarian), new(26, FormationGrantCondition.Barbarian)] : [];

    public static (ScenarioInitialState Scenario, TextCatalog Text) Compile(byte[] exe, ScenarioSource scenario,
        byte[] messages, byte[] biographies, CancellationToken token = default, bool originalTextEdits = true, int? scenarioSlot = null)
    {
        T Read<T>(Func<Stream, T> parser) where T : notnull { token.ThrowIfCancellationRequested(); return scenario.Read(parser); }
        var header = Read(San9ScenarioArchive.ReadHeader);
        var cities = Read(San9ScenarioCityArchive.ReadKnownRecords);
        var zones = Read(San9ScenarioZoneArchive.ReadKnownRecords);
        var personPlaces = cities.Select((c, id) => new { Id = id, X = c.X, Y = c.Y })
            .Concat(zones.Select(z => new { Id = 50 + z.Id, X = z.X, Y = z.Y }))
            .Where(p => p.X != ushort.MaxValue || p.Y != ushort.MaxValue).ToArray();
        if (personPlaces.Any(p => p.X >= 200 || p.Y >= 200))
            throw new InvalidDataException("Invalid configured region coordinates.");
        var configuredRegionIds = personPlaces.Select(p => p.Id).ToHashSet();
        var forces = Read(San9ScenarioForceArchive.ReadKnownRecords);
        var persons = Read(San9ScenarioPersonArchive.ReadKnownRecords);
        var sourceUnits = Read(San9ScenarioUnitArchive.ReadKnownRecords);
        var items = Read(San9ScenarioItemArchive.ReadKnownRecords);
        var countryTitles = Read(San9ScenarioCountryTitleArchive.ReadKnownRecords);
        var ranks = Read(San9ScenarioRankArchive.ReadKnownRecords);
        var offices = Read(San9ScenarioOfficeArchive.ReadKnownRecords);
        var fixedBuildings = Read(San9ScenarioFixedBuildingArchive.ReadKnownRecords);
        var formations = Read(San9ScenarioFormationArchive.ReadKnownRecords);
        var facilityRules = ConstructionContentCompiler.Facilities(fixedBuildings, formations);
        bool direct = scenarioSlot.HasValue;
        byte mode = header.ScenarioModeCode;
        bool standardRules = mode is not (2 or 9);
        using var text = new ScenarioTextReader(messages, exe, originalTextEdits, validatePersonReferences: !direct);
        int scenarioId = scenarioSlot ?? header.ScenarioId;
        text.ReadScenarioTitle(scenarioId, mode);
        text.ReadStrategyHints();
        text.ReadTerrainNames();
        int? Root(int? id)
        {
            if (id is null) return null;
            HashSet<int> visited = [];
            int current = id.Value;
            while (true)
            {
                if (current < 0 || current >= forces.Count || !visited.Add(current)) throw new InvalidDataException("Invalid force ownership chain.");
                int next = forces[current].RuntimeOwningForceId;
                if (next == current) return current;
                current = next;
            }
        }
        var trainingCities = TacticStudyContentCompiler.Compile(configuredRegionIds).Select(c => c.CityId).ToHashSet();
        List<SettlementInitialState> settlements = [];
        Dictionary<int, string> regions = [];
        Dictionary<int, int> regionCities = [];
        for (int i = 0; i < cities.Count; i++)
        {
            if (!configuredRegionIds.Contains(i)) continue;
            var c = cities[i]; string key = text.City($"region.{i}", c.AuxiliaryId1); regions.Add(i, key); regionCities.Add(i, i);
            if (c.Durability == ushort.MaxValue || c.MaxDurability == ushort.MaxValue) continue;
            settlements.Add(new(i, key, Root(c.ForceId), c.X, c.Y, c.Soldiers, c.Durability, c.MaxDurability,
                0,
                trainingCities.Contains(i) ? ["training"] : [])
            { MerchantPresenceChance = c.HasTrader ? 100 : 20, SoldierCapacity = San9ScenarioZoneArchive.CitySoldierCapacity, Population = c.Population, DraftPopulation = c.DraftPopulation, CorpsId = c.ForceId, IsFacilityListEntry = true, Appearance = c.TerrainCode, PublicOrder = c.PublicOrder, Commerce = c.Income, MaxCommerce = c.MaxIncome, Cultivation = c.Harvest, MaxCultivation = c.MaxHarvest });
        }
        foreach (var z in zones)
        {
            int id = 50 + z.Id;
            if (!configuredRegionIds.Contains(id)) continue;
            if (z.CityId is int city) regionCities.Add(id, city); regions.Add(id, text.Region($"region.{id}", z.NameResourceCode));
            if (z.FixedBuildingId is not int type || z.Durability == ushort.MaxValue) continue;
            settlements.Add(new(id, regions[id], Root(z.ForceId), z.X, z.Y, z.Soldiers, z.Durability, fixedBuildings[type].MaxDurability, 0, [])
            { UseRegionalFacilityName = true, SoldierCapacity = facilityRules[type].SoldierCapacity, ConsumesFood = facilityRules[type].ConsumesFood, Kind = San9.Core.Domain.SettlementKind.Facility, CanHostPersons = facilityRules[type].CanHostPersons, CorpsId = z.ForceId, IsFacilityListEntry = fixedBuildings[type].IsFacilityListEntry });
        }
        // Some editors leave ownership bytes on vacant sites after clearing the ruler slot.
        if (direct)
        {
            var occupied = persons.Where(p => p.StatusCode <= 3).Select(p => p.LocationId).ToHashSet();
            for (int i = 0; i < settlements.Count; i++)
            {
                var site = settlements[i];
                if (site.OwnerId is int owner && forces[owner].LeaderCode == ushort.MaxValue && !occupied.Contains(site.Id))
                    settlements[i] = site with { OwnerId = null, CorpsId = null };
            }
        }
        var summaries = settlements.Where(s => s.OwnerId is not null).Select(s => s.OwnerId!.Value).Distinct().Order().Select(id =>
        {
            var f = forces[id];
            if (f.LeaderId is not int leader || leader >= persons.Count) throw new InvalidDataException("Missing force leader.");
            var p = persons[leader];
            bool barbarian = f.IsBarbarian || f.CountryTitleId is >= 4 and <= 8;
            string name = barbarian ? text.Person($"force.{id}", p.FamilyNameResourceCode, p.GivenNameResourceCode) : $"officer.{leader}";
            return new ForceInitialState(id, name, f.ColorCode, f.Trust) { FormationGrants = FormationGrants(f.CountryTitleId), EventHistory = EventContentCompiler.ForceEventHistory(f), HasDeposedEmperor = f.HasEventHistoryMarker(0), BaseTrust = f.BaseTrust, ProvidedTactics = Enumerable.Range(0, San9ScenarioForceArchive.TacticCount).Where(f.HasTactic).ToImmutableArray(), RankId = f.RankGroupId, CountryTitleId = f.CountryTitleId, IsBarbarian = barbarian, LeaderId = leader, FlagGlyph = p.FlagCode < 186 ? p.FlagCode : -1 };
        }).ToArray();
        var officers = OfficerContentCompiler.Compile(persons, settlements, summaries, text, new San9MessageTable(biographies));
        var retained = officers.Select(o => o.State.Id).ToArray();
        summaries = summaries.Select(f => f with { AutomaticSchedulingKey = f.Id, AdviserId = officers.Where(o => o.State.OwnerId == f.Id && o.State.Status == San9.Core.Domain.OfficerStatus.Strategist)
            .Select(o => (int?)o.State.Id).SingleOrDefault() }).ToArray();
        var treasureStates = TreasureContentCompiler.InitialStates(items, officers.Where(o => o.State.Status != San9.Core.Domain.OfficerStatus.Dead).Select(o => o.State.Id).ToHashSet());
        var builtInItems = items.Where(item => item.IsBuiltIn).ToArray();
        var treasureDiplomacy = TreasureContentCompiler.DiplomacyPreferences(exe, persons, retained,
            builtInItems.Select(i => i.Id));
        var information = new InformationDefinitions(
            RankContentCompiler.Compile(ranks, text.RankName, text.RankDescription),
            offices.Where(o => o.IsAssignable).Select(o => new OfficeDefinition(o.Id, text.Office(o.Id), o.CommandCapacity, o.Salary)
                { Description = text.OfficeDescription(o.Id), GovernorPriority = San9ScenarioOfficeArchive.RecordCount - o.Id,
                  AbilityBonuses = OfficerContentCompiler.OfficeBonuses(o),
                  AppointmentGroup = o.CommandCapacity >= 15000 ? OfficeAppointmentGroup.Military : OfficeAppointmentGroup.Civil,
                  FillBeforeOrdinaryOffices = o.Id < 4,
                  RequiredRankId = o.RankGroupId }).ToArray(),
            builtInItems.Select(i =>
            {
                return new TreasureDefinition(i.Id, text.Treasure(i.ResourceId1), i.CategoryId, i.LoyaltyChange, i.TacticId)
                { Description = text.TreasureDescription(i.ResourceId2), ImageKey = TreasureContentCompiler.ImageKey(i),
                  AbilityBonuses = TreasureContentCompiler.AbilityBonuses(i), EscapeMount = i.CategoryId == 0,
                  RetentionGroup = TreasureContentCompiler.RetentionGroup(i),
                  AutomaticDiplomacyOfferAllowed = treasureDiplomacy[i.Id].AutomaticOfferAllowed,
                  FavoredOwnerIds = treasureDiplomacy[i.Id].FavoredOwnerIds };
            }).ToArray(),
            settlements.Where(s => s.CorpsId is not null).Select(s => s.CorpsId!.Value).Distinct().Order().Select(id =>
                new San9.Core.Domain.CorpsState(id, Root(id)!.Value, forces[id].LeaderId ?? throw new InvalidDataException("Missing corps leader."),
                    new San9.Core.Domain.CorpsTreasury(forces[id].Money, forces[id].Food))
                { IsRoot = id == Root(id), Delegation = new San9.Core.Domain.GeneralDelegation() }).ToArray(),
            treasureStates)
        {
            ShowOfficerAges = !header.IgnoresPersonAge,
            MapContextExcludedFacilityIds = ConstructionContentCompiler.MapContextExcludedFacilityIds,
            Tactics = Read(San9ScenarioTacticArchive.ReadKnownRecords)
                .Select(t => new TacticCatalogDefinition(t.Id, text.Tactic(t.Id)) { Description = text.TacticDescription(t.Id),
                    BattleAppearanceId = t.Id is <= 11 or 23 or >= 25 and <= 38 ? t.Id : null }).ToArray(),
            Formations = formations
                .Select(f => new FormationCatalogDefinition(f.Id, text.Formation(f.Id)) { Description = text.FormationDescription(f.Id),
                    Presentation = new(3, 3, Enumerable.Range(0, f.DeploymentSlotCodes.Count).Select(f.GetDeploymentSlotPosition)
                        .Where(p => p is not null).Select(p => new FormationSlot(p!.Value.Column, p.Value.Row)).ToImmutableArray(),
                        f.VisionRadius, f.VisionAngleDegrees, $"formation-diagram-{f.Id}", $"formation-available-{f.Id}") }).ToArray(),
            CountryTitles = PoliticalContentCompiler.Titles(countryTitles, persons, retained,
                id => text.CountryTitle($"country-title.{id}", id),
                id => ExecutableTables.ReadFileInt32(exe, 0x253bb0 + id * 4))
                .Select(title => title with { Description = text.CountryTitleDescription(title.Id) }).ToArray(),
            Relations = summaries.SelectMany(a => summaries.Where(b => b.Id > a.Id).Select(b =>
                new San9.Core.Domain.ForceRelation(a.Id, b.Id, forces[a.Id].DiplomaticRelations[b.Id]))).ToArray()
        };
        var suffixKeys = fixedBuildings.Select(f => (f.Id, Key: text.FacilitySuffix($"facility-suffix.{f.Id}", f.Id)))
                .Where(p => p.Key is not null).ToDictionary(p => p.Id, p => p.Key!);
        var provinceNames = settlements.Where(s => s.Kind == San9.Core.Domain.SettlementKind.City).Select(s => (int)cities[s.Id].AreaCode).Distinct().ToDictionary(id => id, text.Province);
        foreach (var officer in officers)
        {
            var person = persons[officer.State.Id];
            text.MessagePerson(officer.State.Id, person.FamilyNameResourceCode, person.GivenNameResourceCode, person.PortraitResourceCode);
        }
        var catalog = text.Catalog;
        var units = UnitContentCompiler.Compile(sourceUnits, Root);
        // These builders resolve stock story prerequisites. World validation stays outside this boundary.
        T Optional<T>(Func<T> build, T missing = default!)
        {
            try { return build(); }
            catch (InvalidDataException) when (direct) { return missing; }
        }
        T? Story<T>(Func<byte, IReadOnlyList<San9ScenarioPersonRecord>, IEnumerable<int>, T?> build) where T : class =>
            Optional(() => build(mode, persons, retained));
        ImmutableArray<SearchEventDefinition> Search(Func<byte, IReadOnlyList<San9ScenarioPersonRecord>,
            IEnumerable<int>, IReadOnlySet<int>, ImmutableArray<SearchEventDefinition>> build) =>
            Optional(() => build(mode, persons, retained, configuredRegionIds), []);

        var penglai = Optional(() => EventContentCompiler.Penglai(mode, persons, retained, summaries));
        if (direct && penglai is { } activation &&
            (!configuredRegionIds.Contains(activation.PlaceId) ||
             !settlements.Any(s => s.Id == activation.CityId && s.OwnerId == activation.ForceId) ||
             activation.AttachedSettlementIds.Any(id => !settlements.Any(s => s.Id == id && (s.OwnerId is null || s.OwnerId == activation.ForceId))) ||
             activation.OfficerIds.Any(id => !officers.Any(o => o.State.Id == id && o.State.OwnerId == activation.ForceId &&
                 o.State.SettlementId == activation.CityId))))
            penglai = null;
        token.ThrowIfCancellationRequested();
        var snapshot = new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, scenarioId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            header.StartDate.Year, header.StartDate.Month, header.StartDate.Day, null, summaries, settlements.OrderBy(s => s.Id).ToArray(), regions, regionCities)
        { UnbuiltPlaces = personPlaces.Where(p => settlements.All(s => s.Id != p.Id)).Select(p => new San9.Core.Domain.PersonPlace(p.Id, San9.Core.Domain.MapCoordinates.Center(new(p.X, p.Y)))).ToImmutableArray(),
            FacilityNameSuffixKeys = suffixKeys,
            AiPolicy = OriginalAiContentCompiler.Compile(persons, retained),
            PoliticalEvents = PoliticalContentCompiler.Events(mode),
            SunMarriage = Story(EventContentCompiler.SunMarriage),
            HanzhongKing = Story(EventContentCompiler.HanzhongKing),
            FiveTigers = Story(EventContentCompiler.FiveTigers),
            ExpeditionMemorial = Story(EventContentCompiler.ExpeditionMemorial),
            ShanyangGong = Story(EventContentCompiler.ShanyangGong),
            RedCliffs = Story(EventContentCompiler.RedCliffs),
            Guandu = Story(EventContentCompiler.Guandu),
            ChainedPlot = Story(EventContentCompiler.ChainedPlot),
            ThreeVisits = Story(EventContentCompiler.ThreeVisits),
            QiaoMarriage = Story(EventContentCompiler.QiaoMarriage),
            ProvinceCountryTitleIds = PoliticalContentCompiler.ProvinceTitles(countryTitles),
            Terminal = EndingContentCompiler.Terminal(),
            Ending = EndingContentCompiler.Ending(information.Treasures),
            AnnualAppearancesEnabled = standardRules,
            OfficeRequestsEnabled = standardRules,
            CityIndependenceEnabled = standardRules,
            UnitDefectionsEnabled = standardRules,
            SettlementDefectionsEnabled = standardRules,
            ForceEmergenceEnabled = standardRules,
            ForceConsolidationEnabled = standardRules,
            FreeOfficerMigrationEnabled = standardRules,
            Trainees = text.Trainees(),
            TacticCourses = standardRules ? TacticStudyContentCompiler.Compile(settlements.Select(s => s.Id).ToHashSet()) : [],
            FoodExchangeRate = 1, // Reset value; initial xun preparation draws the current monthly rate.
            FoodMarket = EventContentCompiler.FoodMarket(),
            NaturalDeathsEnabled = mode is not (1 or 2 or 9),
            ProvinceNameKeys = provinceNames,
            CityProvinceIds = settlements.Where(s => s.Kind == San9.Core.Domain.SettlementKind.City)
                .ToDictionary(s => s.Id, s => (int)cities[s.Id].AreaCode),
            AttackRequests = [], // TC101 scenarios contain no active request tuples; original saves are not imported.
            ConsumedEventKeys = EventContentCompiler.ConsumedKeys(header.ScenarioWorldFlagWords, header.StartDate),
            SearchEvents = EventContentCompiler.SearchEvents(mode, persons, retained, configuredRegionIds, allowMissing: direct)
                .AddRange(Search(EventContentCompiler.WomenVisits))
                .AddRange(Search(EventContentCompiler.SageVisits))
                .AddRange(Search(EventContentCompiler.PhysicianVisits))
                .AddRange(Optional(() => EventContentCompiler.MerchantInvestments(mode, configuredRegionIds), []))
                .AddRange(EventContentCompiler.Conflicts(mode, persons, retained, configuredRegionIds, allowMissing: direct))
                .AddRange(EventContentCompiler.CommunitySearches(mode, configuredRegionIds))
                .AddRange(EventContentCompiler.Tigers(mode))
                .AddRange(Search(EventContentCompiler.MysticBooks))
                .AddRange(Optional(() => EventContentCompiler.ScholarInsults(mode, persons, retained), []))
                .AddRange(Search(EventContentCompiler.Longevity))
                .AddRange(Search(EventContentCompiler.DivinerVisits))
                .AddRange(penglai is null ? [] : new SearchEventDefinition[] { penglai }),
            Alliance = DiplomacyContentCompiler.Alliance(header.AllianceDurationTurns, forces,
                summaries.Where(f => !f.IsBarbarian).Select(f => f.Id).ToHashSet()),
            CityConnections = PersonnelGeographyCompiler.CityConnections(Read(San9ScenarioSquareArchive.ReadKnownRecords),
                San9ScenarioSquareArchive.MapWidth, San9ScenarioSquareArchive.MapHeight, regionCities,
                zones.Where(z => z.FixedBuildingId == 1).Select(z => 50 + z.Id).ToHashSet()),
            Military = MilitaryContentCompiler.Compile(Read(San9ScenarioSquareArchive.ReadKnownRecords), Read(San9ScenarioTerrainArchive.ReadKnownRecords),
                formations, settlements, zones, fixedBuildings, Read(San9ScenarioTacticArchive.ReadKnownRecords),
                settlements.ToDictionary(s => s.Id, s => s.Kind == San9.Core.Domain.SettlementKind.City
                    ? CityTacticContentCompiler.Compile(s.Id, Enumerable.Range(0, San9ScenarioTacticArchive.RecordCount).Where(cities[s.Id].HasTactic))
                    : Enumerable.Range(0, San9ScenarioTacticArchive.RecordCount).Where(zones[s.Id - 50].HasTactic).ToImmutableArray())) with
                { LinkRules = TacticLinkContentCompiler.Compile(exe, persons, retained, relationshipsEnabled: true),
                    BattleDeathsAllowed = standardRules, DuelCapturesAllowed = mode != 9 },
            Officers = officers, Units = units, Information = information, DomesticPairs = DomesticContentCompiler.Compile(persons),
            ImperialSealId = 79, ImperialCourt = Optional(() => ImperialCourtContentCompiler.Compile(mode, persons, retained), ImperialCourtDefinition.Empty),
            ImperialCourtEnded = ImperialCourtContentCompiler.IsInitiallyEnded(header.ScenarioWorldFlagWords, header.StartDate) };
        token.ThrowIfCancellationRequested();
        snapshot = EventContentCompiler.InitializePenglai(snapshot);
        snapshot = InitializeGarrisons(snapshot);
        snapshot = InitialLeadershipCompiler.Compile(snapshot);
        snapshot.Validate(); catalog.Validate(); return (snapshot, catalog);
    }

    private static ScenarioInitialState InitializeGarrisons(ScenarioInitialState scenario)
    {
        var officers = scenario.Officers.ToDictionary(p => p.State.Id, p => p.State);
        var emperor = scenario.ImperialCourtEnded ? null : scenario.ImperialCourt.SuccessionOrder
            .Select(id => officers[id]).FirstOrDefault(p => p.Status != OfficerStatus.Dead);
        int? courtOwner = emperor is { UnitId: null } && (emperor.SettlementId ?? emperor.RegionId) is int place &&
            scenario.RegionCityIds.TryGetValue(place, out int city)
            ? scenario.Settlements.FirstOrDefault(s => s.Id == city)?.OwnerId : null;
        int? holder = scenario.Information.TreasureStates.FirstOrDefault(t => t.Id == scenario.ImperialSealId)?.HolderId;
        var morale = scenario.Forces.ToDictionary(f => f.Id, f =>
        {
            long cities = scenario.Settlements.Where(s => s.Kind == SettlementKind.City && s.OwnerId == f.Id)
                .Sum(s => EconomyMath.TrustContribution(s.Population, s.DraftPopulation, s.PublicOrder));
            int trust = EconomyMath.TotalTrust(f.BaseTrust, cities, holder is not null && holder == f.LeaderId, courtOwner == f.Id);
            return 40 + (int)Math.Sqrt(trust);
        });
        return scenario with { Settlements = scenario.Settlements.Select(s =>
            s.OwnerId is int owner && s.Soldiers > 0 ? s with { Morale = morale[owner] } : s).ToArray() };
    }
}
