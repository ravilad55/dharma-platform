using System.Collections.Concurrent;
using System.Security.Cryptography;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Dharma.Identity.Infrastructure;

/// <summary>
/// <see cref="ICredentialHasher"/> on ASP.NET Core Identity's <see cref="PasswordHasher{TUser}"/>
/// (shared framework Microsoft.AspNetCore.App, no extra package): format v3, PBKDF2 with HMAC-SHA512,
/// a 128-bit random salt per password and a 256-bit subkey. The format stores its own parameters, so a
/// later increase of <see cref="IterationCount"/> is applied by rehashing at the next successful sign-in.
/// </summary>
public sealed class AspNetCoreCredentialHasher : ICredentialHasher
{
    /// <summary>OWASP Password Storage Cheat Sheet (2023) minimum for PBKDF2-HMAC-SHA512.</summary>
    public const int IterationCount = 210_000;

    private static readonly object Subject = new();
    private readonly PasswordHasher<object> hasher = new(Options.Create(new PasswordHasherOptions
    {
        CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
        IterationCount = IterationCount
    }));

    // A hash of a random value nobody knows, made once per process, used for unknown usernames.
    private readonly Lazy<string> dummyHash;

    public AspNetCoreCredentialHasher() =>
        dummyHash = new Lazy<string>(() => hasher.HashPassword(Subject, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));

    public string Hash(string password) => hasher.HashPassword(Subject, password);

    public PasswordVerification Verify(string? hashedPassword, string password)
    {
        if (hashedPassword is null)
        {
            hasher.VerifyHashedPassword(Subject, dummyHash.Value, password);
            return PasswordVerification.Failed;
        }

        return hasher.VerifyHashedPassword(Subject, hashedPassword, password) switch
        {
            PasswordVerificationResult.Success => PasswordVerification.Success,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordVerification.SuccessRehashNeeded,
            _ => PasswordVerification.Failed
        };
    }
}

/// <summary>In-memory credentials for development without MySQL and for tests. Usernames stay unique.</summary>
public sealed class InMemoryPasswordCredentialStore : IPasswordCredentialStore
{
    private readonly ConcurrentDictionary<Guid, PasswordCredential> byUser = new();
    private readonly object gate = new();

    public Task<PasswordCredential?> GetByNormalizedUsernameAsync(string normalizedUsername, CancellationToken cancellationToken) =>
        Task.FromResult(Copy(byUser.Values.FirstOrDefault(x => x.NormalizedUsername == normalizedUsername)));

    public Task<PasswordCredential?> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(Copy(byUser.GetValueOrDefault(userId)));

    public Task SaveAsync(PasswordCredential credential, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (byUser.Values.Any(x => x.NormalizedUsername == credential.NormalizedUsername && x.UserId != credential.UserId))
                throw new InvalidOperationException("Duplicate username.");
            byUser[credential.UserId] = Copy(credential)!;
        }
        return Task.CompletedTask;
    }

    // Copies, so a caller's change is not stored until it saves, as with the database.
    private static PasswordCredential? Copy(PasswordCredential? source) => source is null ? null : new PasswordCredential
    {
        UserId = source.UserId,
        Username = source.Username,
        NormalizedUsername = source.NormalizedUsername,
        PasswordHash = source.PasswordHash,
        CreatedAt = source.CreatedAt,
        UpdatedAt = source.UpdatedAt,
        PasswordChangedAt = source.PasswordChangedAt
    };
}
