using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>
/// Who runs a pooja shop. Stored as its name in <c>pooja_shops.OperatedBy</c>.
/// <list type="bullet">
/// <item><see cref="Dharma"/>: run by Dharma administrators; it never has an owner (<c>OwnerUserId</c> is null).</item>
/// <item><see cref="Partner"/>: run by an independent shop owner; it always has one (<c>OwnerUserId</c> is set).</item>
/// </list>
/// The database enforces the same rule with the check constraint <see cref="ShopRules.OwnershipCheckConstraint"/>.
/// </summary>
public enum ShopOperatedBy
{
    Dharma,
    Partner
}

/// <summary>API codes for <see cref="ShopOperatedBy"/>: <c>dharma</c> and <c>partner</c>.</summary>
public static class ShopOperatedByCodes
{
    public const string Dharma = "dharma";
    public const string Partner = "partner";

    public static string Of(ShopOperatedBy operatedBy) => operatedBy == ShopOperatedBy.Dharma ? Dharma : Partner;

    public static bool TryParse(string? value, out ShopOperatedBy operatedBy)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case Dharma: operatedBy = ShopOperatedBy.Dharma; return true;
            case Partner: operatedBy = ShopOperatedBy.Partner; return true;
            default: operatedBy = default; return false;
        }
    }
}

/// <summary>Field limits and invariants of a pooja shop, shared by validation and the database mapping.</summary>
public static class ShopRules
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 500;
    public const int ContactPhoneMaxLength = 32;
    public const int ContactEmailMaxLength = 254;
    public const int CityMaxLength = 100;
    public const int OperatedByMaxLength = 20;

    public const string OwnershipCheckConstraint = "CK_pooja_shops_OperatedBy_Owner";

    /// <summary>
    /// The reason recorded for every activation. Administrators do not choose one. The audit trail
    /// stores reason codes in lower case only, so the business name ADMIN_ACTIVATED is kept as
    /// <c>admin_activated</c>.
    /// </summary>
    public const string AdminActivatedReason = "admin_activated";

    /// <summary>
    /// Reason codes an administrator must choose from when deactivating (suspending) a shop. Stored as the
    /// audit record's reason, in lower case.
    /// </summary>
    public static readonly IReadOnlySet<string> DeactivationReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "verification_pending", "policy_violation", "quality_issue", "owner_request", "temporarily_closed", "other"
    };

    /// <summary>
    /// The optional explanation of a deactivation is kept in the audit record. This is the most an
    /// audit value holds, so the explanation is never cut short.
    /// </summary>
    public const int DeactivationExplanationMaxLength = AuditRedaction.MaxValueLength;

    /// <summary>
    /// An explanation with this many digits in a row (spaces, hyphens, brackets and plus signs between
    /// them allowed) is refused, because it could be a phone number: no full phone number may reach the
    /// audit trail. Contact phone numbers have at least 7 digits. Dots, slashes and commas break the run,
    /// so dates such as 15.01.2027 or 15/01/2027 and amounts such as 1,50,000 are accepted. Calendar
    /// dates written with hyphens (2027-01-15, 15-01-2027, 01-15-2027) are accepted too: they add no
    /// digits to the run, though digits on either side of them still count together.
    /// </summary>
    public const int PhoneLikeDigitCount = ContactDetails.PhoneLikeDigitCount;

    /// <summary>Dharma-operated shops have no owner; partner-operated shops have one.</summary>
    public static bool IsValidOwnership(ShopOperatedBy operatedBy, Guid? ownerUserId) => operatedBy switch
    {
        ShopOperatedBy.Dharma => ownerUserId is null,
        ShopOperatedBy.Partner => ownerUserId is { } owner && owner != Guid.Empty,
        _ => false
    };
}
