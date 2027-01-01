using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Client.Godot.Settings;
using San9.Core.Domain;

namespace San9.Client.Godot.Tests;

public sealed class CompanionSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "san9-companion-tests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_directory, "companion-settings.json");

    [Fact]
    public void ExistingPreferencesUseDefaultsForMissingOptionsAndPreserveOtherSettings()
    {
        var store = new CompanionSettingsStore(FilePath);
        var rules = new CompanionSettings { InfiniteLifespan = true, TraineeDevelopmentEnabled = false, TraineeFemalePercent = 0,
            SkipAutoSearchEvents = false, ComputerTreasureSearchEnabled = false };
        store.Save(new(rules, true));
        var document = JsonNode.Parse(File.ReadAllBytes(FilePath))!;
        Assert.True(document["settings"]!.AsObject().Remove("traineeDevelopmentEnabled"));
        Assert.True(document["settings"]!.AsObject().Remove("traineeFemalePercent"));
        Assert.True(document["settings"]!.AsObject().Remove("skipAutoSearchEvents"));
        Assert.True(document["settings"]!.AsObject().Remove("computerTreasureSearchEnabled"));
        File.WriteAllText(FilePath, document.ToJsonString(), Encoding.UTF8);
        Assert.Equal(rules with { TraineeDevelopmentEnabled = true, TraineeFemalePercent = -1, SkipAutoSearchEvents = true,
            ComputerTreasureSearchEnabled = true }, store.Load().Rules);
    }

    [Fact]
    public void ExistingPreferencesLeaveOptionalForceSettingsDisabled()
    {
        var store = new CompanionSettingsStore(FilePath);
        var rules = new CompanionSettings { InfiniteLifespan = true, PreserveBarbarianOfficersOnElimination = true,
            PlayerFrontierStock = PlayerPressureLevel.Strong, PlayerAttackBias = PlayerPressureLevel.Normal, ExploitPlayerWars = true,
            HarderPlayerCaptiveRecruitment = true };
        store.Save(new(rules, true));
        var document = JsonNode.Parse(File.ReadAllBytes(FilePath))!;
        foreach (string field in new[] { "preserveBarbarianOfficersOnElimination", "playerFrontierStock", "playerAttackBias",
            "exploitPlayerWars", "harderPlayerCaptiveRecruitment" })
            Assert.True(document["settings"]!.AsObject().Remove(field));
        File.WriteAllText(FilePath, document.ToJsonString(), Encoding.UTF8);
        Assert.Equal(new CompanionSettings { InfiniteLifespan = true, PreserveBarbarianOfficersOnElimination = false,
            PlayerFrontierStock = PlayerPressureLevel.Off, PlayerAttackBias = PlayerPressureLevel.Off, ExploitPlayerWars = false }, store.Load().Rules);
    }

    [Fact]
    public void DynamicFlagsAreOptionalInExistingPreferencesAndCanBeDisabled()
    {
        var store = new CompanionSettingsStore(FilePath);
        var original = CompanionConfiguration.Default with { DynamicFlags = false, TraditionalFlagLetters = false, HighResolutionFlagLetters = false };
        store.Save(original);
        Assert.Equal(original, store.Load());
        var document = JsonNode.Parse(File.ReadAllBytes(FilePath))!.AsObject();
        Assert.True(document.Remove("dynamicFlags"));
        Assert.True(document.Remove("traditionalFlagLetters"));
        Assert.True(document.Remove("highResolutionFlagLetters"));
        File.WriteAllText(FilePath, document.ToJsonString(), Encoding.UTF8);
        Assert.True(store.Load().DynamicFlags);
        Assert.True(store.Load().TraditionalFlagLetters);
        Assert.True(store.Load().HighResolutionFlagLetters);
    }

    [Fact]
    public void StandaloneConfigurationRoundTripsAndInvalidDraftCannotReplaceIt()
    {
        var store = new CompanionSettingsStore(FilePath);
        var defaults = store.Load();
        Assert.Equal(CompanionConfiguration.Default, defaults);
        Assert.False(defaults.Rules.ComputerCorpsOptions.AutomaticOrganization);
        Assert.True(defaults.Rules.ComputerTreasureSearchEnabled);
        Assert.True(defaults.Rules.PlayerDelegatedCorpsOptions.AutomaticOrganization);
        Assert.False(defaults.FormationAppearanceEnabled);
        Assert.False(defaults.DisableMapSpeech);
        Assert.False(Directory.Exists(_directory));
        var settings = new CompanionSettings
        {
            AllowDelegatedCorpsOrders = true, PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full, PlayerAutoDomesticEnabled = true, OfficerAbilityCap = 125,
            DisableComputerForceConsolidation = true,
            PlayerFrontierStock = PlayerPressureLevel.Normal, PlayerAttackBias = PlayerPressureLevel.Extreme, ExploitPlayerWars = true,
            PreserveBarbarianOfficersOnElimination = true,
            DisableComputerPrisonerExecution = true,
            DisablePlayerPrisonerExecution = true,
            HarderPlayerCaptiveRecruitment = true,
            InfiniteLifespan = true,
            TraineeDevelopmentEnabled = false,
            TraineeFemalePercent = 100,
            EnableNavalTacticFallback = true, TacticAllocation = new(0, 1, 2, 3, 4),
            PlayerAutoSearchEnabled = true, PlayerAutoSearchMinimumPolitics = 60,
            SkipAutoSearchEvents = false, HideRoutineSearchReports = true, ComputerTreasureSearchEnabled = false,
            ConfigureTacticsOnFormationSelection = true,
            ComputerRevenuePercent = 125, ComputerHarvestPercent = 200,
            CityBattleDamagePercent = 50,
            NoRetreatCaptureBonus = 20,
            UseHighestAbilityForCapture = true,
            BattleDeathProtectionThreshold = 125,
            AllowCommanderBattleDeaths = true,
            DuelDeathCoefficient = 5,
            ComputerStrategyPermissions = new() { Alienate = false, Burn = false },
            PlayerDelegatedStrategyPermissions = new() { Seize = false, Gossip = false },
            ComputerDiplomacyPermissions = new() { Gift = false, Surrender = false },
            PlayerDelegatedDiplomacyPermissions = new() { RequestAttack = false, ReturnPrisoner = false },
            ComputerCorpsOptions = new() { AutomaticOrganization = true, DomesticDelegationRecruitment = true, CrossCorpsTransport = false },
            PlayerDelegatedCorpsOptions = new() { CrossCorpsRelief = false },
        };
        var configuration = new CompanionConfiguration(settings, true) { DisableMapSpeech = true };
        store.Save(configuration);
        Assert.Equal(configuration, new CompanionSettingsStore(FilePath).Load());
        byte[] saved = File.ReadAllBytes(FilePath);
        foreach (var invalid in new[] {
            settings with { PlayerCorpsAutomation = (PlayerCorpsAutomationMode)99 }, settings with { OfficerAbilityCap = 99 }, settings with { PlayerAutoSearchMinimumPolitics = -1 },
            settings with { ComputerRevenuePercent = -1 }, settings with { ComputerHarvestPercent = -1 },
            settings with { PlayerFrontierStock = (PlayerPressureLevel)4 }, settings with { PlayerAttackBias = (PlayerPressureLevel)(-1) },
            settings with { CityBattleDamagePercent = -1 }, settings with { NoRetreatCaptureBonus = -1 },
            settings with { NoRetreatCaptureBonus = 101 }, settings with { BattleDeathProtectionThreshold = -1 },
            settings with { TraineeFemalePercent = -2 }, settings with { TraineeFemalePercent = 101 },
            settings with { DuelDeathCoefficient = -1 }, settings with { DuelDeathCoefficient = 11 } })
            Assert.Throws<ArgumentOutOfRangeException>(() => store.Save(new(invalid, false)));
        foreach (var invalid in new[] {
            settings with { ComputerStrategyPermissions = null! }, settings with { PlayerDelegatedStrategyPermissions = null! },
            settings with { ComputerDiplomacyPermissions = null! }, settings with { PlayerDelegatedDiplomacyPermissions = null! },
            settings with { ComputerCorpsOptions = null! }, settings with { PlayerDelegatedCorpsOptions = null! } })
            Assert.Throws<ArgumentNullException>(() => store.Save(new(invalid, false)));
        Assert.Equal(saved, File.ReadAllBytes(FilePath));

        foreach (string field in new[] { "formationAppearanceEnabled", "disableMapSpeech" })
        {
            var incompleteSettings = JsonNode.Parse(saved)!.AsObject();
            incompleteSettings.Remove(field);
            File.WriteAllText(FilePath, incompleteSettings.ToJsonString(), Encoding.UTF8);
            Assert.Throws<JsonException>(() => store.Load());
        }

        var document = JsonNode.Parse(saved)!;
        document["settings"]!.AsObject().Remove("officerAbilityCap");
        string incomplete = document.ToJsonString();
        File.WriteAllText(FilePath, incomplete, Encoding.UTF8);
        Assert.Throws<JsonException>(() => store.Load());
        Assert.Equal(incomplete, File.ReadAllText(FilePath, Encoding.UTF8));

        document = JsonNode.Parse(saved)!;
        document["settings"]!["computerStrategyPermissions"]!.AsObject().Remove("burn");
        File.WriteAllText(FilePath, document.ToJsonString(), Encoding.UTF8);
        Assert.Throws<JsonException>(() => store.Load());
    }

    [Theory]
    [InlineData("computerDiplomacyPermissions", null)]
    [InlineData("playerDelegatedDiplomacyPermissions", null)]
    [InlineData("computerDiplomacyPermissions", "gift")]
    [InlineData("playerDelegatedDiplomacyPermissions", "requestAttack")]
    [InlineData("computerDiplomacyPermissions", "returnPrisoner")]
    [InlineData("playerDelegatedDiplomacyPermissions", "surrender")]
    [InlineData("computerCorpsOptions", null)]
    [InlineData("playerDelegatedCorpsOptions", null)]
    [InlineData("computerCorpsOptions", "automaticOrganization")]
    [InlineData("playerDelegatedCorpsOptions", "automaticOrganization")]
    [InlineData("computerCorpsOptions", "domesticDelegationRecruitment")]
    [InlineData("playerDelegatedCorpsOptions", "domesticDelegationRecruitment")]
    [InlineData("computerCorpsOptions", "crossCorpsTransport")]
    [InlineData("playerDelegatedCorpsOptions", "crossCorpsTransport")]
    [InlineData("computerCorpsOptions", "crossCorpsRelief")]
    [InlineData("playerDelegatedCorpsOptions", "crossCorpsRelief")]
    public void IncompleteAutomaticOptionsAreRejectedWithoutChangingTheFile(string scope, string? field)
    {
        var store = new CompanionSettingsStore(FilePath);
        store.Save(CompanionConfiguration.Default);
        var document = JsonNode.Parse(File.ReadAllText(FilePath, Encoding.UTF8))!;
        if (field is null) document["settings"]!.AsObject().Remove(scope);
        else document["settings"]![scope]!.AsObject().Remove(field);
        string incomplete = document.ToJsonString();
        File.WriteAllText(FilePath, incomplete, Encoding.UTF8);
        Assert.Throws<JsonException>(() => store.Load());
        Assert.Equal(incomplete, File.ReadAllText(FilePath, Encoding.UTF8));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
