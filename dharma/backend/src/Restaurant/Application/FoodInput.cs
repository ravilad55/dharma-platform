using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Dharma.Restaurant.Application;

/// <summary>Trims and checks what people type. The lengths are those of the columns.</summary>
internal static partial class FoodInput
{
    public static FoodApplication Clean(FoodApplication input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input with
        {
            LegalName = Text(input.LegalName, "legalName", 200), DisplayName = Text(input.DisplayName, "displayName", 200), Profile = Clean(input.Profile)
        };
    }

    public static FoodBusinessProfile Clean(FoodBusinessProfile input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var email = OptionalText(input.ContactEmail, "contactEmail", 254);
        if (email is not null && !(MailAddress.TryCreate(email, out var parsed) && parsed.Address == email)) throw Invalid("contactEmail");
        var gstin = OptionalText(input.Gstin, "gstin", 15)?.ToUpperInvariant();
        if (gstin is not null && !Gstin().IsMatch(gstin)) throw Invalid("gstin");
        return new FoodBusinessProfile(Phone(input.ContactPhone), email, gstin);
    }

    public static FoodOutletProfile Clean(FoodOutletProfile input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Latitude is < -90 or > 90) throw Invalid("latitude");
        if (input.Longitude is < -180 or > 180) throw Invalid("longitude");
        if (input.Latitude is null != input.Longitude is null) throw Invalid("longitude");
        var country = Text(input.Country, "country", 2).ToUpperInvariant();
        if (!Country().IsMatch(country)) throw Invalid("country");
        return new FoodOutletProfile(
            Text(input.Name, "name", 200), Phone(input.ContactPhone), Text(input.AddressLine1, "addressLine1", 300), Text(input.City, "city", 100),
            Text(input.State, "state", 100), Text(input.PostalCode, "postalCode", 20), country, OptionalText(input.Description, "description", 500),
            OptionalText(input.AddressLine2, "addressLine2", 300), Round(input.Latitude), Round(input.Longitude));
    }

    public static string Text(string? value, string field, int maxLength) => OptionalText(value, field, maxLength) ?? throw Invalid(field);

    public static string? OptionalText(string? value, string field, int maxLength)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return text?.Length > maxLength || (text is not null && text.Any(char.IsControl)) ? throw Invalid(field) : text;
    }

    public static string Phone(string? value)
    {
        var phone = Text(value, "contactPhone", 32).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return PhoneNumber().IsMatch(phone) ? phone : throw Invalid("contactPhone");
    }

    // The precision of the columns, so that a saved value equals the one that was sent back.
    private static decimal? Round(decimal? value) => value is { } number ? decimal.Round(number, 6) : null;

    private static FoodException Invalid(string field) => FoodException.InvalidField(field);

    [GeneratedRegex(@"^\+[0-9]{8,15}\z")]
    private static partial Regex PhoneNumber();

    [GeneratedRegex(@"^[0-9A-Z]{15}\z")]
    private static partial Regex Gstin();

    [GeneratedRegex(@"^[A-Z]{2}\z")]
    private static partial Regex Country();
}
