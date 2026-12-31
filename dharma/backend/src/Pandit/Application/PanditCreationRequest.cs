using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Dharma.Pandit.Application;

/// <summary>What is kept about a creation with an <c>Idempotency-Key</c>. It has hashes and ids only, and stays as long as the Pandit.</summary>
internal sealed record PanditCreation(string RequestKey, string Fingerprint, Guid PanditId);

/// <summary>
/// The stored form of a client's <c>Idempotency-Key</c>, by the same rules as for orders and stock: a hash of the user, the operation and the key,
/// so one administrator's key never returns another one's result. Stored keys are permanent: never change these calculations.
/// </summary>
internal static class PanditCreationKey
{
    public const int ClientKeyMaxLength = 100;

    /// <summary>Null without a key: then nothing protects from a repetition, as before keys existed.</summary>
    public static string? Of(Guid administratorId, string? clientKey)
    {
        if (clientKey is null) return null;
        if (clientKey.Length is 0 or > ClientKeyMaxLength || !clientKey.All(character => character is > ' ' and <= '~' and not ','))
            throw new PanditException("idempotency_key_invalid", 400, $"Send an Idempotency-Key header with 1 to {ClientKeyMaxLength} visible ASCII characters, without spaces and commas.", audited: false);
        return "client:" + Hash($"{administratorId:N}|pandit_create|{clientKey}");
    }

    /// <summary>Of the cleaned input, so that spaces around a value make no difference. Every value has its length, so that no two inputs have the same text.</summary>
    public static string Fingerprint(PanditRegistration input)
    {
        var text = new StringBuilder("pandit_create");
        void Add(string name, string? value)
        {
            if (value is not null) text.Append(CultureInfo.InvariantCulture, $"|{name}={value.Length}:{value}");
        }
        Add("legalName", input.LegalName);
        Add("displayName", input.Profile.DisplayName);
        Add("description", input.Profile.Description);
        Add("experienceYears", input.Profile.ExperienceYears.ToString(CultureInfo.InvariantCulture));
        Add("city", input.Profile.City);
        Add("state", input.Profile.State);
        foreach (var language in input.Profile.Languages) Add("language", language);
        return Hash(text.ToString());
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
