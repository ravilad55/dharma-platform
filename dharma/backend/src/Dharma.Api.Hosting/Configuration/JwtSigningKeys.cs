using System.Security.Cryptography;
using System.Text;
using Dharma.Identity.Application;
using Microsoft.IdentityModel.Tokens;

namespace Dharma.Api.Hosting.Configuration;

/// <summary>
/// Startup validation and validation-key set for a host's JWT signing keys.
/// </summary>
/// <remarks>
/// Each API host is configured with its own key from its own secret, so the hosts never share a key.
/// Three independent checks separate the two token types: signing key, issuer and audience. A token
/// minted for one host fails all three on the other.
/// </remarks>
public static class JwtSigningKeys
{
    /// <summary>Throws <see cref="InvalidOperationException"/> if the host's token settings are unsafe or inconsistent.</summary>
    public static void Validate(AuthPolicyOptions policy, AuthClient client, bool isProduction)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (string.IsNullOrWhiteSpace(policy.Audience))
            throw new InvalidOperationException("Authentication:Audience must be configured.");
        if (string.IsNullOrWhiteSpace(policy.Issuer))
            throw new InvalidOperationException("Authentication:Issuer must be configured.");

        var other = client == AuthClient.Admin
            ? (Audience: AuthPolicyOptions.CustomerAudience, Issuer: AuthPolicyOptions.CustomerIssuer, Name: "customer")
            : (Audience: AuthPolicyOptions.AdminAudience, Issuer: AuthPolicyOptions.AdminIssuer, Name: "admin");
        if (policy.Audience == other.Audience)
            throw new InvalidOperationException($"This API must not use the {other.Name} token audience.");
        if (policy.Issuer == other.Issuer)
            throw new InvalidOperationException($"This API must not use the {other.Name} token issuer.");

        RequireStrongKey(policy.SigningKey, "Authentication:SigningKey");
        if (isProduction && string.IsNullOrWhiteSpace(policy.SigningKeyId))
            throw new InvalidOperationException("Authentication:SigningKeyId must be configured in production.");

        var keyIds = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(policy.SigningKeyId)) keyIds.Add(policy.SigningKeyId);
        for (var index = 0; index < policy.PreviousSigningKeys.Count; index++)
        {
            var previous = policy.PreviousSigningKeys[index];
            var name = $"Authentication:PreviousSigningKeys:{index}";
            if (string.IsNullOrWhiteSpace(previous.KeyId))
                throw new InvalidOperationException($"{name}:KeyId must be configured.");
            if (!keyIds.Add(previous.KeyId))
                throw new InvalidOperationException($"{name}:KeyId duplicates another signing key id.");
            RequireStrongKey(previous.Key, $"{name}:Key");
            if (string.Equals(previous.Key, policy.SigningKey, StringComparison.Ordinal))
                throw new InvalidOperationException($"{name}:Key must differ from the active signing key.");
        }
    }

    /// <summary>The active key plus any previous keys, for token validation only.</summary>
    public static IReadOnlyList<SecurityKey> ValidationKeys(AuthPolicyOptions policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var keys = new List<SecurityKey> { Create(policy.SigningKey, policy.SigningKeyId) };
        keys.AddRange(policy.PreviousSigningKeys.Select(previous => Create(previous.Key, previous.KeyId)));
        return keys;
    }

    /// <summary>
    /// A short, non-reversible fingerprint for logs, so operators can confirm that the two hosts run
    /// different keys and that a rotation took effect. It never reveals key material.
    /// </summary>
    public static string Fingerprint(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("dharma-jwt-key-fingerprint:" + key)))[..12];

    private static SymmetricSecurityKey Create(string key, string? keyId) =>
        new(Encoding.UTF8.GetBytes(key)) { KeyId = string.IsNullOrWhiteSpace(keyId) ? null : keyId };

    private static void RequireStrongKey(string key, string name)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"{name} must be configured.");
        if (Encoding.UTF8.GetByteCount(key) < AuthPolicyOptions.MinimumSigningKeyBytes)
            throw new InvalidOperationException($"{name} must be at least {AuthPolicyOptions.MinimumSigningKeyBytes} bytes.");
    }
}
