namespace Dharma.Identity.Domain;

/// <summary>Role codes stored in <c>roles.Code</c> and issued as JWT role claims.</summary>
public static class RoleCodes
{
    public const string Customer = "CUSTOMER";
    public const string PoojaShop = "POOJA_SHOP";
    public const string Admin = "ADMIN";

    /// <summary>Roles that may sign in through the admin login mode. Active members of a partner organisation may too, without a role.</summary>
    public static readonly IReadOnlySet<string> Portal = new HashSet<string>(StringComparer.Ordinal) { Admin, PoojaShop };

    /// <summary>
    /// Picks the value of the legacy single-valued <c>scope</c> field: the most privileged role held.
    /// Clients should read the full role list instead.
    /// </summary>
    public static string PrimaryScope(IReadOnlyCollection<string> roles) =>
        roles.Contains(Admin) ? Admin
        : roles.Contains(PoojaShop) ? PoojaShop
        : roles.Contains(Customer) ? Customer
        : roles.FirstOrDefault() ?? string.Empty;
}

public sealed record Role(Guid Id, string Code, string? Description = null)
{
    public static readonly Role Customer = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), RoleCodes.Customer, "Customer");
    public static readonly Role PoojaShop = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), RoleCodes.PoojaShop, "Pooja shop owner");
    public static readonly Role Admin = new(Guid.Parse("33333333-3333-3333-3333-333333333333"), RoleCodes.Admin, "Platform administrator");
}

public sealed class UserRole
{
    public Guid UserId { get; init; }
    public Guid RoleId { get; init; }
    public DateTimeOffset AssignedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class CustomerProfile
{
    public Guid UserId { get; init; }
    public string? Preferences { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class AuthAuditEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string EventType { get; init; } = string.Empty;
    public Guid? UserId { get; init; }
    public Guid? SessionId { get; init; }
    public Guid? ChallengeId { get; init; }
    public string Outcome { get; init; } = string.Empty;
    public string? Reason { get; init; }
    public string CorrelationId { get; init; } = string.Empty;
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    public string? SafeMetadata { get; init; }
}
