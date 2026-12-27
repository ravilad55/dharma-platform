namespace Dharma.Restaurant.Domain;

/// <summary>
/// Whether the public catalogue shows an outlet. This is stricter than <see cref="OrderAcceptance.IsDiscoverable"/>, which stays as it was accepted: the
/// product owner decided on 2026-12-27 that only outlets with a verified licence that has not expired are shown, until a food-law adviser has confirmed
/// the rule (doc 31 §2).
/// </summary>
public static class PublicListing
{
    public static bool Includes(OutletOperatingState state, DateTimeOffset instant) =>
        OrderAcceptance.IsDiscoverable(state) && state.Licence.Verified is { } verified && verified.Licence.IsValidAt(instant, state.TimeZone);
}
