using San9.Core.Domain;

namespace San9.Core.Simulation;

public static class AppointmentRules
{
    public const uint RewardCost = 100;

    public static bool IsSubordinate(OfficerState person, ForceState force) =>
        !person.IsDormant && person.IsServing && person.Status != OfficerStatus.Ruler &&
        person.OwnerId == force.Id && person.Id != force.LeaderId;

    public static CommandRejection RewardEligibility(OfficerState person, ForceState force)
    {
        if (!IsSubordinate(person, force)) return CommandRejection.PersonUnavailable;
        if (person.RewardedThisXun) return CommandRejection.AlreadyRewarded;
        return person.Loyalty >= 100 ? CommandRejection.LoyaltyAtMaximum : CommandRejection.None;
    }

    public static IEnumerable<int> ReservedOffices(IEnumerable<OfficerState> serving, IReadOnlySet<int> candidates) =>
        serving.Where(p => !candidates.Contains(p.Id)).Select(p => p.OfficeId).OfType<int>();

    public static bool DetainedAtPost(OfficerState person, int owner, SettlementState? place) =>
        !person.IsDormant && person.Status == OfficerStatus.Captive && person.OwnerId != owner &&
        place is { IsDormant: false, IsDestroyed: false, CanHostPersons: true } && place.Facility?.BuilderUnitId is null &&
        place.Id == person.SettlementId && place.OwnerId == owner;

    public static bool IsGiftCargo(IEnumerable<PersistentTask> tasks, int treasureId) =>
        tasks.Any(t => t.Gift?.Offer.TreasureId == treasureId || t.ReturnCargo?.Offer.TreasureId == treasureId);
}
