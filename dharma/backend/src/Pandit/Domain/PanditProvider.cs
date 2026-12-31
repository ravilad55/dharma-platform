namespace Dharma.Pandit.Domain;

/// <summary>A refusal by the rules of Pandit providers. The code is part of the API.</summary>
public sealed class PanditRuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Whether Dharma works with the provider at present. It says nothing about the verification.</summary>
public enum ProviderStatus
{
    /// <summary>Also a new provider that was never activated.</summary>
    Inactive = 1,
    Active = 2
}

public enum DeactivationReason
{
    RequestedByPandit = 1,
    QualityConcern = 2,
    /// <summary>Needs an internal note.</summary>
    Other = 3
}

/// <summary>Why, when and by whom a provider was deactivated.</summary>
public sealed record ProviderDeactivation
{
    private ProviderDeactivation(string code, string? note, Guid byUserId, DateTimeOffset at)
    {
        Code = code;
        Note = PanditNote.Accept(note, required: code == PanditCodes.Other);
        DeactivatedByUserId = PanditRules.RequireUser(byUserId);
        DeactivatedAtUtc = at.ToUniversalTime();
    }

    public string Code { get; }
    /// <summary>For administrators only.</summary>
    public string? Note { get; }
    public Guid DeactivatedByUserId { get; }
    public DateTimeOffset DeactivatedAtUtc { get; }

    internal static ProviderDeactivation Create(DeactivationReason reason, string? note, Guid byUserId, DateTimeOffset at) => new(PanditCodes.Of(reason), note, byUserId, at);

    /// <summary>From stored values. The rules are checked again.</summary>
    public static ProviderDeactivation Restore(string code, string? note, Guid byUserId, DateTimeOffset at) =>
        PanditCodes.Find<DeactivationReason>(code, PanditCodes.Of) is { } reason ? Create(reason, note, byUserId, at) : throw new InvalidOperationException("The stored deactivation reason is unknown.");
}

/// <summary>
/// The provider side of a Pandit: an organisation of one person in V1. Its status is separate from the verification and from the memberships, and
/// none of the three ever changes another one. What they mean together is worked out by <see cref="PanditReadiness"/>.
/// </summary>
public sealed record PanditProvider
{
    public const string StatusConflict = "provider_status_conflict";
    public const string NotVerified = "verification_required";
    public const string AccountRequired = "account_required";

    private PanditProvider(Guid organizationId, ProviderStatus status, ProviderDeactivation? deactivation)
    {
        if (organizationId == Guid.Empty) throw new ArgumentException("A provider is required.", nameof(organizationId));
        (OrganizationId, Status, Deactivation) = (organizationId, status, deactivation);
    }

    public Guid OrganizationId { get; }
    public ProviderStatus Status { get; private init; }

    /// <summary>Null while the provider is active, and before its first activation.</summary>
    public ProviderDeactivation? Deactivation { get; private init; }

    public static PanditProvider Create(Guid organizationId) => new(organizationId, ProviderStatus.Inactive, null);

    /// <summary>From stored values. Refuses a combination that no command can produce.</summary>
    public static PanditProvider Restore(Guid organizationId, ProviderStatus status, ProviderDeactivation? deactivation) =>
        Enum.IsDefined(status) && (status != ProviderStatus.Active || deactivation is null)
            ? new PanditProvider(organizationId, status, deactivation)
            : throw new InvalidOperationException("The stored provider contradicts itself.");

    /// <param name="verification">Only a verified Pandit is activated.</param>
    /// <param name="hasReachableMember">Whether an active membership with an active account exists.</param>
    public PanditProvider Activate(PanditVerification verification, bool hasReachableMember)
    {
        ArgumentNullException.ThrowIfNull(verification);
        if (Status == ProviderStatus.Active) throw new PanditRuleException(StatusConflict, "The provider is active already.");
        if (verification.Status != VerificationStatus.Verified) throw new PanditRuleException(NotVerified, "Only a verified Pandit can be activated.");
        if (!hasReachableMember) throw new PanditRuleException(AccountRequired, "Link an active account to this Pandit first.");
        return this with { Status = ProviderStatus.Active, Deactivation = null };
    }

    public PanditProvider Deactivate(DeactivationReason reason, string? note, Guid byUserId, DateTimeOffset at) => Status == ProviderStatus.Active
        ? this with { Status = ProviderStatus.Inactive, Deactivation = ProviderDeactivation.Create(reason, note, byUserId, at) }
        : throw new PanditRuleException(StatusConflict, "The provider is not active.");
}

/// <summary>What still stands in the way of working with a Pandit. It is worked out each time and never stored.</summary>
public static class PanditReadiness
{
    public const string ProviderInactive = "provider_inactive";
    public const string NotVerified = "not_verified";
    public const string NoActiveMember = "no_active_member";

    /// <summary>Empty if nothing is missing.</summary>
    public static IReadOnlyList<string> Missing(PanditProvider provider, PanditVerification verification, bool hasReachableMember)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(verification);
        var missing = new List<string>(3);
        if (provider.Status != ProviderStatus.Active) missing.Add(ProviderInactive);
        if (verification.Status != VerificationStatus.Verified) missing.Add(NotVerified);
        if (!hasReachableMember) missing.Add(NoActiveMember);
        return missing;
    }
}
