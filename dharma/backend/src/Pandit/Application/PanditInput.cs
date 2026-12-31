using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <summary>Trims and checks what administrators type. The lengths are those of the columns. No text may hold contact details or the number of an identity document.</summary>
internal static class PanditInput
{
    public const int MaxExperienceYears = 80;
    public const int MaxLanguages = 10;

    public static PanditRegistration Clean(PanditRegistration input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Profile);
        var profile = input.Profile;
        if (profile.ExperienceYears is < 0 or > MaxExperienceYears) throw PanditException.InvalidField("experienceYears");
        return new PanditRegistration(Text(input.LegalName, "legalName", 200), new PanditProfile(
            Text(profile.DisplayName, "displayName", 200), OptionalText(profile.Description, "description", 2000, severalLines: true), profile.ExperienceYears,
            Text(profile.City, "city", 100), Text(profile.State, "state", 100), Languages(profile.Languages)));
    }

    /// <summary>The length and whether it is required are rules of the domain.</summary>
    public static string? Note(string? note)
    {
        if (note is null) return null;
        if (ContactDetails.HasForbiddenControlCharacters(note)) throw PanditException.InvalidField("note");
        return HoldsPrivateNumbers(note) ? throw PrivateData("note") : note;
    }

    private static List<string> Languages(IReadOnlyList<string>? languages)
    {
        if (languages is null || languages.Count is 0 or > MaxLanguages) throw PanditException.InvalidField("languages");
        var cleaned = languages.Select(language => Text(language, "languages", 40)).ToList();
        // They are stored in one column, separated by this character.
        return cleaned.Any(language => language.Contains('|', StringComparison.Ordinal)) || cleaned.Distinct(StringComparer.OrdinalIgnoreCase).Count() != cleaned.Count
            ? throw PanditException.InvalidField("languages")
            : cleaned;
    }

    private static string Text(string? value, string field, int maxLength) => OptionalText(value, field, maxLength) ?? throw PanditException.InvalidField(field);

    private static string? OptionalText(string? value, string field, int maxLength, bool severalLines = false) =>
        CheckText(value, maxLength, severalLines, () => PanditException.InvalidField(field), field);

    /// <summary>Trimmed; null for blank text. The one check for all texts of this module.</summary>
    internal static string? CheckText(string? value, int maxLength, bool severalLines, Func<PanditException> invalid, string field)
    {
        var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (text is null) return null;
        if (text.Length > maxLength || (severalLines ? ContactDetails.HasForbiddenControlCharacters(text) : text.Any(char.IsControl))) throw invalid();
        return HoldsPrivateNumbers(text) ? throw PrivateData(field) : text;
    }

    private static bool HoldsPrivateNumbers(string text) => ContactDetails.AreIn(text) || IdentityNumbers.AreIn(text);

    private static PanditException PrivateData(string field) =>
        new("private_data_not_allowed", 400, "Do not enter phone numbers, email addresses or numbers of identity documents.", audited: false, field: field);
}
