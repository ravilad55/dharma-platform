using Dharma.Identity.Domain;

namespace Dharma.Identity.Application;

/// <summary><c>POST /api/v1/auth/admin/login</c> on Dharma.Admin.Api.</summary>
public sealed record AdminPasswordLoginRequest(string? Username, string? Password);

/// <summary>
/// Limits of the admin password sign-in, bound from <c>Authentication:PasswordLogin</c>. Every
/// attempt counts, successful or not, against both the username and the client address, so a
/// guessing run is slowed down whether it targets one account or many.
/// </summary>
public sealed record PasswordLoginOptions
{
    public const string SectionName = "Authentication:PasswordLogin";

    public int MaxAttemptsPerUsername { get; init; } = 10;
    public int MaxAttemptsPerIpAddress { get; init; } = 30;
    public TimeSpan AttemptWindow { get; init; } = TimeSpan.FromMinutes(15);
}

public enum PasswordVerification
{
    Failed,
    Success,
    /// <summary>Correct, but hashed with older parameters: store a new hash.</summary>
    SuccessRehashNeeded
}

/// <summary>Slow, salted password hashing. Implemented with ASP.NET Core Identity's PasswordHasher.</summary>
public interface ICredentialHasher
{
    string Hash(string password);

    /// <summary>
    /// Checks a password. With a null <paramref name="hashedPassword"/> it verifies against a fixed
    /// dummy hash and returns <see cref="PasswordVerification.Failed"/>, so an unknown username costs
    /// the same time as a wrong password.
    /// </summary>
    PasswordVerification Verify(string? hashedPassword, string password);
}

public interface IPasswordCredentialStore
{
    Task<PasswordCredential?> GetByNormalizedUsernameAsync(string normalizedUsername, CancellationToken cancellationToken);
    Task<PasswordCredential?> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Inserts or updates. The database refuses a second credential with the same normalised username.</summary>
    Task SaveAsync(PasswordCredential credential, CancellationToken cancellationToken);
}

/// <summary>Admin sign-in with a username and password. Additive to the OTP sign-in, which is unchanged.</summary>
public interface IAdminPasswordAuthService
{
    /// <summary>
    /// Signs in an existing, active account that holds the ADMIN role and has a password credential.
    /// Every refusal (unknown username, wrong password, inactive account, no ADMIN role) is the same
    /// 401 <c>invalid_credentials</c>. Creates the same session, refresh token and access token as the
    /// admin OTP sign-in. Never creates an OTP challenge or sends a message.
    /// </summary>
    Task<AuthSession> LoginAsync(AdminPasswordLoginRequest request, string? ipAddress, CancellationToken cancellationToken = default);
}

/// <summary>
/// Rules for a new password, applied when an operator sets or rotates one (never at sign-in, so a
/// later change of the rules does not lock anybody out). Length matters most: 12 to 128 characters,
/// spaces and any Unicode allowed, no composition rules (NIST SP 800-63B §5.1.1.2).
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 12;

    /// <summary>Long passphrases are welcome; the cap only stops oversized input from costing hashing time.</summary>
    public const int MaxLength = 128;

    // Well-known passwords of 12 or more characters. A local list only: no breached-password service
    // is approved for this project. Compared case-insensitively.
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "123456789012", "1234567890123", "12345678901234", "123456789012345", "1234567890qwerty",
        "qwertyuiopasdf", "qwertyuiop123", "qwerty123456", "qwertyqwerty", "1q2w3e4r5t6y", "1qaz2wsx3edc",
        "password1234", "password12345", "password123456", "passwordpassword", "password@123", "password@1234",
        "p@ssw0rd1234", "p@ssword1234", "administrator", "administrator1", "admin1234567", "admin@123456",
        "adminadmin123", "letmein12345", "welcome12345", "welcome@1234", "iloveyou1234", "changeme1234",
        "trustno1trustno1", "abcdefghijkl", "abcdefghijk1", "abc123abc123", "aaaaaaaaaaaa", "000000000000",
        "111111111111", "987654321098", "dharma123456", "dharmaadmin1", "dharma@12345", "dharmaportal",
        "india1234567", "jaishreeram1", "jaishriram123", "omnamahshivaya"
    };

    /// <summary>A user-facing reason the password is refused, or null when it is acceptable.</summary>
    public static string? Validate(string? password, string? username)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinLength)
            return $"The password must be at least {MinLength} characters.";
        if (password.Length > MaxLength)
            return $"The password must be at most {MaxLength} characters.";
        if (password.Any(char.IsControl))
            return "The password must not contain control characters such as tabs or line breaks.";
        if (string.IsNullOrWhiteSpace(password) || password.Distinct().Count() == 1)
            return "The password must not be a single repeated character.";
        if (!string.IsNullOrEmpty(username) && password.Contains(username.Trim(), StringComparison.OrdinalIgnoreCase))
            return "The password must not contain the username.";
        if (Common.Contains(password.Trim()))
            return "This password is too common. Choose a longer passphrase.";
        return null;
    }
}
