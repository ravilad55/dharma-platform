using System.Globalization;

namespace Dharma.Identity.Domain;

/// <summary>
/// Admin sign-in names. Stored as entered (for display) and as a normalised form (lower case,
/// invariant culture) that is unique and used for every lookup, so sign-in ignores case.
/// </summary>
public static class Username
{
    public const int MinLength = 3;
    public const int MaxLength = 64;

    /// <summary>The lookup form: trimmed and lower-cased with the invariant culture.</summary>
    public static string Normalize(string value) => value.Trim().ToLower(CultureInfo.InvariantCulture);

    /// <summary>
    /// Rules for a new username: 3–64 characters, ASCII letters, digits, '.', '_' and '-', starting and
    /// ending with a letter or digit. No '@', so a username is never mistaken for an e-mail address,
    /// and no '+', so it is never mistaken for a phone number.
    /// </summary>
    public static bool TryCreate(string? value, out string? username, out string? normalized)
    {
        username = value?.Trim();
        normalized = null;
        if (string.IsNullOrEmpty(username) || username.Length is < MinLength or > MaxLength
            || !IsLetterOrDigit(username[0]) || !IsLetterOrDigit(username[^1])
            || username.Any(c => !IsLetterOrDigit(c) && c is not ('.' or '_' or '-')))
        {
            username = null;
            return false;
        }

        normalized = Normalize(username);
        return true;
    }

    private static bool IsLetterOrDigit(char c) => char.IsAsciiLetterOrDigit(c);
}

/// <summary>
/// The username and password hash of one account. Only ADMIN accounts receive one (see
/// AdminCredentialService); the password itself is never stored.
/// </summary>
public sealed class PasswordCredential
{
    public required Guid UserId { get; init; }
    public required string Username { get; init; }
    public required string NormalizedUsername { get; init; }
    public required string PasswordHash { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the password was last set by an operator. A rehash with stronger parameters does not change it.</summary>
    public DateTimeOffset PasswordChangedAt { get; set; }
}
