using System.Net.Mail;
using System.Text.RegularExpressions;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>
/// A shop as an administrator edits it. <see cref="ContactPhone"/> is unmasked here because this is
/// the single-shop editing view; lists and audit records never carry it.
/// </summary>
public sealed record AdminShopDetailDto(
    Guid Id,
    string Name,
    string OperatedBy,
    Guid? OwnerUserId,
    string? Description,
    string? ContactPhone,
    string? ContactEmail,
    string? City,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string Version);

/// <summary>New shop. <c>OwnerUserId</c> is required for a partner shop and must be absent for a Dharma shop.</summary>
public sealed record CreateShopInput(
    string? Name,
    string? OperatedBy,
    Guid? OwnerUserId = null,
    string? Description = null,
    string? ContactPhone = null,
    string? ContactEmail = null,
    string? City = null);

/// <summary>Replaces a shop's profile. Name is required; blank optional fields clear them.</summary>
public sealed record ShopProfileInput(
    string? Name,
    string? Description = null,
    string? ContactPhone = null,
    string? ContactEmail = null,
    string? City = null);

/// <summary>Who runs the shop: <c>dharma</c> (no owner) or <c>partner</c> (with an eligible owner).</summary>
public sealed record ShopOwnershipInput(string? OperatedBy, Guid? OwnerUserId = null);

/// <summary>
/// Deactivation (suspension) of a shop. <c>Reason</c> is required: one of
/// <see cref="ShopRules.DeactivationReasons"/>, case-insensitive. <c>Explanation</c> is optional free text
/// of at most <see cref="ShopRules.DeactivationExplanationMaxLength"/> characters, kept whole in the audit
/// record; it may not contain a phone number, an email address or text the audit trail would redact as a
/// credential.
/// </summary>
public sealed record ShopDeactivationInput(string? Reason, string? Explanation = null);

public interface IShopAdministrationService
{
    Task<AdminShopDetailDto> CreateAsync(AuditActor actor, CreateShopInput input, CancellationToken cancellationToken = default);
    Task<AdminShopDetailDto> UpdateAsync(AuditActor actor, Guid id, ShopProfileInput input, string? ifMatch, CancellationToken cancellationToken = default);
    Task<AdminShopDetailDto> ActivateAsync(AuditActor actor, Guid id, string? ifMatch, CancellationToken cancellationToken = default);
    Task<AdminShopDetailDto> DeactivateAsync(AuditActor actor, Guid id, ShopDeactivationInput input, string? ifMatch, CancellationToken cancellationToken = default);
    Task<AdminShopDetailDto> ChangeOwnershipAsync(AuditActor actor, Guid id, ShopOwnershipInput input, string? ifMatch, CancellationToken cancellationToken = default);
}

/// <summary>
/// Shop commands for central administrators (callers must have passed the AdminOnly policy).
/// <list type="bullet">
/// <item>Dharma-operated shops never have an owner; partner shops always have one who is active and
/// holds POOJA_SHOP at the moment of the change. The database check constraint enforces the first part
/// as well.</item>
/// <item>The owner check runs inside the command's transaction under the role-assignment lock, which is
/// held until that transaction commits or rolls back, so POOJA_SHOP cannot be removed in between.</item>
/// <item>Every new shop, Dharma-operated or partner, starts inactive. Activation is a separate, audited
/// step with the fixed reason <see cref="ShopRules.AdminActivatedReason"/>; activating a partner shop
/// checks its current owner again, the same way and in the same transaction.</item>
/// <item>Deactivation needs a reason code and may carry an explanation; it never depends on the owner.</item>
/// <item>Shops are never deleted. Changing ownership touches only the shop row: products, carts and
/// orders keep referencing the same shop id.</item>
/// <item>Updates require the current version (If-Match). A request that changes nothing writes nothing
/// and is not audited.</item>
/// <item>Audit records hold the name, city, operating model, owner id and status. Contact phone, email
/// and description are never copied into them; only the names of changed fields are.</item>
/// </list>
/// </summary>
public sealed partial class ShopAdministrationService(
    IShopStore store,
    IShopOwnerEligibilityCheck ownerEligibility,
    AuditedCatalogOperation operation) : IShopAdministrationService
{
    public const string TargetType = "pooja_shop";
    public const string CreateAction = "catalog.shop.create";
    public const string UpdateAction = "catalog.shop.update";
    public const string ActivateAction = "catalog.shop.activate";
    public const string DeactivateAction = "catalog.shop.deactivate";
    public const string OwnershipAction = "catalog.shop.ownership_change";
    // Shops have no unique business values; a duplicate key would be an id collision.
    private const string ConflictCode = "shop_conflict";

    public Task<AdminShopDetailDto> CreateAsync(AuditActor actor, CreateShopInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new FieldErrors("shop_invalid");
        var profile = ValidateProfile(errors, input.Name, input.Description, input.ContactPhone, input.ContactEmail, input.City);
        var ownership = ValidateOwnership(errors, input.OperatedBy, input.OwnerUserId);
        errors.ThrowIfAny();

        var id = Guid.NewGuid();
        return operation.RunAsync(actor, CreateAction, TargetType, id, ConflictCode, async (audit, ct) =>
        {
            if (ownership.OperatedBy == ShopOperatedBy.Partner)
                await RequireEligibleOwnerAsync(audit, ownership.OwnerUserId!.Value, OwnerCheck.NewOwner, ct);
            var now = EntityVersion.Truncate(audit.Now);
            var created = new ShopSnapshot(id, ownership.OwnerUserId, profile.Name, IsActive: false, now, now,
                ownership.OperatedBy, profile.Description, profile.ContactPhone, profile.ContactEmail, profile.City);
            EnsureOwnershipInvariant(created);
            await store.StageShopCreateAsync(created, ct);
            audit.Succeeded(null, AuditValues(created));
            return ToDto(created);
        }, cancellationToken);
    }

    public Task<AdminShopDetailDto> UpdateAsync(AuditActor actor, Guid id, ShopProfileInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireIfMatch(ifMatch);
        var errors = new FieldErrors("shop_invalid");
        var profile = ValidateProfile(errors, input.Name, input.Description, input.ContactPhone, input.ContactEmail, input.City);
        errors.ThrowIfAny();

        return operation.RunAsync(actor, UpdateAction, TargetType, id, ConflictCode, async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(id, ifMatch, ct);
            var changed = ChangedProfileFields(current, profile);
            if (changed.Count == 0) return ToDto(current); // nothing changed: no write, no audit record

            var updated = current with
            {
                Name = profile.Name,
                Description = profile.Description,
                ContactPhone = profile.ContactPhone,
                ContactEmail = profile.ContactEmail,
                City = profile.City,
                UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now)
            };
            await store.StageShopUpdateAsync(current, updated, ct);
            var after = AuditValues(updated);
            after["changedFields"] = string.Join(',', changed);
            audit.Succeeded(AuditValues(current), after);
            return ToDto(updated);
        }, cancellationToken);
    }

    public Task<AdminShopDetailDto> ActivateAsync(AuditActor actor, Guid id, string? ifMatch, CancellationToken cancellationToken = default)
    {
        RequireIfMatch(ifMatch);

        return operation.RunAsync(actor, ActivateAction, TargetType, id, ConflictCode, async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(id, ifMatch, ct);
            if (current.IsActive) return ToDto(current); // already active: no owner check, no write, no audit record

            // A partner shop goes live only while its owner exists, is active and holds POOJA_SHOP. The check
            // takes the role-assignment lock and keeps it until this transaction commits or rolls back, so
            // the owner cannot lose POOJA_SHOP between the check and the activation.
            if (current.OperatedBy == ShopOperatedBy.Partner)
            {
                EnsureOwnershipInvariant(current);
                await RequireEligibleOwnerAsync(audit, current.OwnerUserId!.Value, OwnerCheck.CurrentOwner, ct);
            }

            var updated = current with { IsActive = true, UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now) };
            await store.StageShopUpdateAsync(current, updated, ct);
            audit.Succeeded(AuditValues(current), AuditValues(updated), ShopRules.AdminActivatedReason);
            return ToDto(updated);
        }, cancellationToken);
    }

    public Task<AdminShopDetailDto> DeactivateAsync(AuditActor actor, Guid id, ShopDeactivationInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireIfMatch(ifMatch);
        var errors = new FieldErrors("shop_invalid");
        var reason = ValidateDeactivationReason(errors, input.Reason);
        var explanation = ValidateExplanation(errors, input.Explanation);
        errors.ThrowIfAny();

        return operation.RunAsync(actor, DeactivateAction, TargetType, id, ConflictCode, async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(id, ifMatch, ct);
            if (!current.IsActive) return ToDto(current); // already inactive: no write, no audit record

            // No owner check: a shop can always be taken offline, whatever the state of its owner.
            var updated = current with { IsActive = false, UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now) };
            await store.StageShopUpdateAsync(current, updated, ct);
            var after = AuditValues(updated);
            if (explanation is not null) after[ExplanationAuditKey] = explanation;
            audit.Succeeded(AuditValues(current), after, reason);
            return ToDto(updated);
        }, cancellationToken);
    }

    public Task<AdminShopDetailDto> ChangeOwnershipAsync(AuditActor actor, Guid id, ShopOwnershipInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireIfMatch(ifMatch);
        var errors = new FieldErrors("shop_invalid");
        var ownership = ValidateOwnership(errors, input.OperatedBy, input.OwnerUserId);
        errors.ThrowIfAny();

        return operation.RunAsync(actor, OwnershipAction, TargetType, id, ConflictCode, async (audit, ct) =>
        {
            var current = await LoadForChangeAsync(id, ifMatch, ct);
            if (current.OperatedBy == ownership.OperatedBy && current.OwnerUserId == ownership.OwnerUserId)
                return ToDto(current); // same operating model and owner: no write, no audit record

            // A Dharma shop only gets an owner together with becoming a partner shop (this same command),
            // and a partner owner is checked under the role lock, held until this transaction ends.
            if (ownership.OperatedBy == ShopOperatedBy.Partner)
                await RequireEligibleOwnerAsync(audit, ownership.OwnerUserId!.Value, OwnerCheck.NewOwner, ct);

            var updated = current with
            {
                OperatedBy = ownership.OperatedBy,
                OwnerUserId = ownership.OwnerUserId,
                UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, audit.Now)
            };
            EnsureOwnershipInvariant(updated);
            await store.StageShopUpdateAsync(current, updated, ct);
            var after = AuditValues(updated);
            after["change"] = ChangeKind(current.OperatedBy, updated.OperatedBy);
            audit.Succeeded(AuditValues(current), after);
            return ToDto(updated);
        }, cancellationToken);
    }

    /// <summary>Whose eligibility is checked: an owner being assigned, or a partner shop's owner when it is activated.</summary>
    private enum OwnerCheck { NewOwner, CurrentOwner }

    /// <summary>
    /// Takes the role-assignment lock (kept until the operation's transaction ends) and requires the user to
    /// exist, be active and hold POOJA_SHOP; otherwise 409 <c>owner_not_eligible</c>, audited as Denied with
    /// <c>owner_not_found</c>, <c>owner_inactive</c> or <c>owner_missing_role</c>.
    /// </summary>
    private async Task RequireEligibleOwnerAsync(AuditedCatalogOperation.AuditScope audit, Guid ownerUserId, OwnerCheck kind, CancellationToken cancellationToken)
    {
        var check = audit.HoldUntilCompleted(await ownerEligibility.LockAndCheckAsync(ownerUserId, cancellationToken));
        if (check.IsEligible) return;
        var newOwner = kind == OwnerCheck.NewOwner;
        var (reason, message) = check.Eligibility switch
        {
            ShopOwnerEligibility.UserNotFound => ("owner_not_found", newOwner ? "This user does not exist." : "The owner no longer exists."),
            ShopOwnerEligibility.UserInactive => ("owner_inactive", newOwner ? "This user's account is deactivated." : "The owner's account is deactivated."),
            _ => ("owner_missing_role", newOwner
                ? "This user does not have the POOJA_SHOP role. Grant it first."
                : "The owner does not have the POOJA_SHOP role. Grant it first.")
        };
        var detail = newOwner
            ? "The chosen owner cannot own a shop."
            : "The shop's owner cannot run it, so the shop stays inactive. Fix the owner's account or transfer the shop first.";
        throw new CatalogAdminException("owner_not_eligible", 409, detail, audited: true,
            errors: new Dictionary<string, string[]>(StringComparer.Ordinal) { ["ownerUserId"] = [message] }, auditReason: reason);
    }

    private async Task<ShopSnapshot> LoadForChangeAsync(Guid id, string? ifMatch, CancellationToken cancellationToken)
    {
        var current = await store.GetShopAsync(id, cancellationToken)
            ?? throw new CatalogAdminException("shop_not_found", 404, "The shop was not found.");
        if (!EntityVersion.Matches(ifMatch, current.UpdatedAtUtc))
            throw new CatalogAdminException("version_mismatch", 412, "This shop was changed by someone else. Reload it and try again.", audited: true);
        return current;
    }

    private static void RequireIfMatch(string? ifMatch)
    {
        if (EntityVersion.FromIfMatch(ifMatch) is null)
            throw new CatalogAdminException("precondition_required", 428, "Send the current version in the If-Match header.");
    }

    // Last line before the database constraint: a violation here is a programming error (audited as Failed).
    private static void EnsureOwnershipInvariant(ShopSnapshot shop)
    {
        if (!ShopRules.IsValidOwnership(shop.OperatedBy, shop.OwnerUserId))
            throw new InvalidOperationException("A Dharma-operated shop must have no owner and a partner shop must have one.");
    }

    private sealed record Profile(string Name, string? Description, string? ContactPhone, string? ContactEmail, string? City);

    private sealed record Ownership(ShopOperatedBy OperatedBy, Guid? OwnerUserId);

    private static Profile ValidateProfile(FieldErrors errors, string? name, string? description, string? contactPhone, string? contactEmail, string? city)
    {
        var validName = errors.RequiredText("name", name, ShopRules.NameMaxLength, "Name");
        var validDescription = errors.OptionalText("description", description, ShopRules.DescriptionMaxLength, "Description");
        var validCity = errors.OptionalText("city", city, ShopRules.CityMaxLength, "City");

        var phone = errors.OptionalText("contactPhone", contactPhone, ShopRules.ContactPhoneMaxLength, "Contact phone");
        if (phone is not null && phone.Length <= ShopRules.ContactPhoneMaxLength && !IsPlausiblePhone(phone))
            errors.Add("contactPhone", "Enter a phone number of 7 to 15 digits; only +, spaces, hyphens and brackets are allowed besides digits.");

        var email = errors.OptionalText("contactEmail", contactEmail, ShopRules.ContactEmailMaxLength, "Contact email");
        if (email is not null && email.Length <= ShopRules.ContactEmailMaxLength && !IsPlainEmail(email))
            errors.Add("contactEmail", "Enter a valid email address.");

        return new Profile(validName, validDescription, phone, email, validCity);
    }

    private static Ownership ValidateOwnership(FieldErrors errors, string? operatedBy, Guid? ownerUserId)
    {
        if (!ShopOperatedByCodes.TryParse(operatedBy, out var parsed))
        {
            errors.Add("operatedBy", "Choose dharma or partner.");
            return new Ownership(ShopOperatedBy.Dharma, null);
        }
        var owner = ownerUserId == Guid.Empty ? null : ownerUserId;
        if (parsed == ShopOperatedBy.Partner && owner is null)
            errors.Add("ownerUserId", "A partner shop needs an owner.");
        if (parsed == ShopOperatedBy.Dharma && owner is not null)
            errors.Add("ownerUserId", "A Dharma-operated shop cannot have an owner.");
        return new Ownership(parsed, parsed == ShopOperatedBy.Partner ? owner : null);
    }

    private static string ValidateDeactivationReason(FieldErrors errors, string? reason)
    {
        var code = reason?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(code)) errors.Add("reason", $"A reason is required. Choose one of: {DeactivationReasonList}.");
        else if (!ShopRules.DeactivationReasons.Contains(code)) errors.Add("reason", $"Choose one of: {DeactivationReasonList}.");
        return code ?? string.Empty;
    }

    /// <summary>
    /// Trimmed, or null when blank. It goes into the audit record, so it is refused when it is too long
    /// to be kept whole, has control characters other than line breaks and tabs, contains something
    /// that may be a phone number or an email address, or looks like a credential to the audit trail's
    /// redaction (<see cref="AuditRedaction.RedactValue"/>), which would replace the whole explanation
    /// with <see cref="AuditRedaction.Redacted"/>. An accepted explanation is stored exactly as trimmed.
    /// </summary>
    private static string? ValidateExplanation(FieldErrors errors, string? explanation)
    {
        var text = errors.OptionalText("explanation", explanation, ShopRules.DeactivationExplanationMaxLength, "Explanation");
        if (text is null || text.Length > ShopRules.DeactivationExplanationMaxLength) return text;
        if (text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
            errors.Add("explanation", "Remove control characters; only line breaks and tabs are allowed.");
        if (ContainsContactDetails(text))
            errors.Add("explanation",
                $"Leave out phone numbers and email addresses: the explanation is kept in the audit trail. {ShopRules.PhoneLikeDigitCount} or more digits in a row, even with spaces, hyphens or brackets between them, count as a phone number; dates such as 2027-01-15 do not.");
        if (!string.Equals(AuditRedaction.RedactValue(text), text, StringComparison.Ordinal))
            errors.Add("explanation",
                "Rephrase it: the audit trail hides text that looks like a credential (32 or more letters, digits or + / = _ in a row, a JWT, or \"bearer\" followed by a word), and would hide this whole explanation.");
        return text;
    }

    /// <summary>Whether free text may hold a phone number or an email address. Also used for inventory notes.</summary>
    internal static bool ContainsContactDetails(string text) => ContainsPhoneLikeNumber(text) || EmailLike().IsMatch(text);

    /// <summary>
    /// <see cref="ShopRules.PhoneLikeDigitCount"/> or more digits (any script) in a row, ignoring the
    /// separators phone numbers are written with: spaces, hyphens, brackets and plus signs.
    /// <para>
    /// A calendar date written with hyphens (<c>2027-01-15</c>, <c>15-01-2027</c> or <c>01-15-2027</c>:
    /// a year from 1900 to 2099, a month from 1 to 12 and a day from 1 to 31, in digits of any script)
    /// adds no digits. It does not end a run either, so digits written on both sides of a date still
    /// count together, and a phone number cannot hide behind one.
    /// </para>
    /// </summary>
    internal static bool ContainsPhoneLikeNumber(string text)
    {
        // Digits of every script as ASCII, one character for one, so that dates are recognised whatever
        // digits they are written in; then each date is blanked out with spaces, which the count below
        // treats as a separator.
        var characters = text.Select(character => char.IsDigit(character) ? (char)('0' + (int)char.GetNumericValue(character)) : character).ToArray();
        foreach (Match date in HyphenatedDate().Matches(new string(characters)))
            characters.AsSpan(date.Index, date.Length).Fill(' ');

        var digits = 0;
        foreach (var character in characters)
        {
            if (char.IsDigit(character))
            {
                if (++digits >= ShopRules.PhoneLikeDigitCount) return true;
            }
            else if (character is not (' ' or ' ' or '-' or '(' or ')' or '+'))
            {
                digits = 0;
            }
        }
        return false;
    }

    private static readonly string DeactivationReasonList = string.Join(", ", ShopRules.DeactivationReasons.Order(StringComparer.Ordinal));

    /// <summary>The audit value that carries a deactivation's explanation.</summary>
    public const string ExplanationAuditKey = "explanation";

    [GeneratedRegex(@"[^\s@]@[^\s@]+\.[^\s@]")]
    private static partial Regex EmailLike();

    // A whole calendar date with hyphens, in ASCII digits: year-month-day, day-month-year or
    // month-day-year. Not part of a longer number: no digit directly before or after it.
    [GeneratedRegex(@"(?<![0-9])(?:(?:19|20)[0-9]{2}-(?:0?[1-9]|1[0-2])-(?:0?[1-9]|[12][0-9]|3[01])|(?:0?[1-9]|[12][0-9]|3[01])-(?:0?[1-9]|1[0-2])-(?:19|20)[0-9]{2}|(?:0?[1-9]|1[0-2])-(?:0?[1-9]|[12][0-9]|3[01])-(?:19|20)[0-9]{2})(?![0-9])")]
    private static partial Regex HyphenatedDate();

    private static bool IsPlausiblePhone(string value) =>
        PhoneCharacters().IsMatch(value) && value.Count(char.IsAsciiDigit) is >= 7 and <= 15;

    private static bool IsPlainEmail(string value) =>
        MailAddress.TryCreate(value, out var address)
        && string.Equals(address.Address, value, StringComparison.Ordinal)
        && address.DisplayName.Length == 0
        && address.Host.Contains('.', StringComparison.Ordinal);

    [GeneratedRegex("^\\+?[0-9 ()-]+$")]
    private static partial Regex PhoneCharacters();

    private static List<string> ChangedProfileFields(ShopSnapshot current, Profile profile)
    {
        var changed = new List<string>();
        if (!string.Equals(current.Name, profile.Name, StringComparison.Ordinal)) changed.Add("name");
        if (!string.Equals(current.Description, profile.Description, StringComparison.Ordinal)) changed.Add("description");
        if (!string.Equals(current.ContactPhone, profile.ContactPhone, StringComparison.Ordinal)) changed.Add("contactPhone");
        if (!string.Equals(current.ContactEmail, profile.ContactEmail, StringComparison.Ordinal)) changed.Add("contactEmail");
        if (!string.Equals(current.City, profile.City, StringComparison.Ordinal)) changed.Add("city");
        return changed;
    }

    private static string ChangeKind(ShopOperatedBy from, ShopOperatedBy to) => (from, to) switch
    {
        (ShopOperatedBy.Partner, ShopOperatedBy.Partner) => "partner_transfer",
        (ShopOperatedBy.Dharma, ShopOperatedBy.Partner) => "dharma_to_partner",
        _ => "partner_to_dharma"
    };

    // No contact phone, email or description: only identifiers and non-personal shop attributes.
    private static Dictionary<string, string?> AuditValues(ShopSnapshot shop) => new(StringComparer.Ordinal)
    {
        ["name"] = shop.Name,
        ["city"] = shop.City,
        ["operatedBy"] = ShopOperatedByCodes.Of(shop.OperatedBy),
        ["ownerUserId"] = shop.OwnerUserId?.ToString(),
        ["isActive"] = shop.IsActive ? "true" : "false"
    };

    public static AdminShopDetailDto ToDto(ShopSnapshot shop) => new(
        shop.Id, shop.Name, ShopOperatedByCodes.Of(shop.OperatedBy), shop.OwnerUserId, shop.Description, shop.ContactPhone,
        shop.ContactEmail, shop.City, shop.IsActive, shop.CreatedAtUtc, shop.UpdatedAtUtc, EntityVersion.Of(shop.UpdatedAtUtc));
}
