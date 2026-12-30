using System.Globalization;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Admin.Api.Controllers;

// Answers of the food endpoints. Administrators and partners get types of their own: internal notes, the ids of administrators and archive entries
// exist only in the first group. A field named version holds the value for If-Match.

// ---- businesses ----

public sealed record AdminFoodRejectionDto(string Reason, string? Note, DateTimeOffset RejectedAtUtc, Guid RejectedByUserId);

public sealed record AdminFoodArchiveDto(string Reason, string? Note, DateTimeOffset ArchivedAtUtc, Guid ArchivedByUserId)
{
    internal static AdminFoodArchiveDto? Of(ArchiveEntry? entry) => entry is null ? null : new(entry.Code, entry.Note, entry.ArchivedAtUtc, entry.ArchivedByUserId);
}

public sealed record FoodNamesDto(string LegalName, string DisplayName, string Version)
{
    internal static FoodNamesDto Of(PartnerOrganization organization) => new(organization.LegalName, organization.DisplayName, FoodETag.Organization(organization.Version));
}

public sealed record FoodContactDto(string ContactPhone, string? ContactEmail, string? Gstin)
{
    internal static FoodContactDto Of(FoodBusinessProfile profile) => new(profile.ContactPhone, profile.ContactEmail, profile.Gstin);
}

/// <param name="Id">The business.</param>
/// <param name="Names">With a version of their own.</param>
/// <param name="Status"><c>pending_approval</c>, <c>approved</c>, <c>suspended</c> or <c>rejected</c>.</param>
/// <param name="Contact">Contact and tax number.</param>
/// <param name="PreviousBusinessId">The rejected application that this one follows.</param>
/// <param name="Rejection">Only of a rejected one.</param>
/// <param name="Archive">Only of an archived one.</param>
/// <param name="Version">For everything but the names.</param>
public sealed record AdminFoodBusinessDto(
    Guid Id, FoodNamesDto Names, string Status, FoodContactDto Contact, Guid? PreviousBusinessId, AdminFoodRejectionDto? Rejection, AdminFoodArchiveDto? Archive, string Version)
{
    internal static AdminFoodBusinessDto Of(FoodBusinessDetails details, PartnerOrganization organization)
    {
        var business = details.Business;
        return new AdminFoodBusinessDto(business.Id, FoodNamesDto.Of(organization), FoodCodes.Of(business.Status), FoodContactDto.Of(details.Profile), business.PreviousApplicationId,
            business.Rejection is { } rejection ? new(rejection.Code, rejection.Note, rejection.RejectedAtUtc, rejection.RejectedByUserId) : null,
            AdminFoodArchiveDto.Of(business.Archived), details.ETag);
    }
}

public sealed record AdminFoodBusinessListItemDto(
    Guid Id, string LegalName, string DisplayName, string Status, string? RejectionReason, bool IsArchived, Guid? PreviousBusinessId, DateTimeOffset AppliedAtUtc, string Version);

public sealed record AdminFoodBusinessPageDto(IReadOnlyList<AdminFoodBusinessListItemDto> Items, int Page, int PageSize, int TotalCount)
{
    internal static AdminFoodBusinessPageDto Of(FoodBusinessPage page) => new(
        [.. page.Items.Select(item => new AdminFoodBusinessListItemDto(item.Organization.Id, item.Organization.LegalName, item.Organization.DisplayName, FoodCodes.Of(item.Details.Business.Status),
            item.Details.Business.Rejection?.Code, item.Details.Business.Archived is not null, item.Details.Business.PreviousApplicationId, item.CreatedAtUtc, item.Details.ETag))],
        page.Page, page.PageSize, page.TotalCount);
}

/// <summary>A business without an owner who can sign in.</summary>
public sealed record FoodOwnerAlertDto(Guid BusinessId, string Code);

/// <summary>Reason and time, never the note or the administrator.</summary>
public sealed record PartnerFoodRejectionDto(string Reason, DateTimeOffset RejectedAtUtc);

/// <param name="Id">The business.</param>
/// <param name="LegalName">The company.</param>
/// <param name="DisplayName">As customers know it.</param>
/// <param name="Status">As for administrators.</param>
/// <param name="Role">What the caller is in this business.</param>
/// <param name="Contact">Only for owners; otherwise null.</param>
/// <param name="PreviousBusinessId">The rejected application that this one follows.</param>
/// <param name="Rejection">Only of a rejected one.</param>
public sealed record PartnerFoodBusinessDto(
    Guid Id, string LegalName, string DisplayName, string Status, string Role, FoodContactDto? Contact, Guid? PreviousBusinessId, PartnerFoodRejectionDto? Rejection)
{
    internal static PartnerFoodBusinessDto Of(FoodOwnBusiness own)
    {
        var business = own.Details.Business;
        return new PartnerFoodBusinessDto(business.Id, own.Organization.LegalName, own.Organization.DisplayName, FoodCodes.Of(business.Status), FoodCodes.Of(own.Role),
            own.Role == FoodMemberRole.Owner ? FoodContactDto.Of(own.Details.Profile) : null, business.PreviousApplicationId,
            business.Rejection is { } rejection ? new(rejection.Code, rejection.RejectedAtUtc) : null);
    }
}

// ---- outlets ----

public sealed record FoodOutletProfileDto(
    string Name, string? Description, string ContactPhone, string AddressLine1, string? AddressLine2, string City, string State, string PostalCode, string Country,
    decimal? Latitude, decimal? Longitude, string TimeZoneId);

public sealed record FoodServicesDto(bool DineIn, bool Takeaway, bool Delivery);

/// <summary>Amounts in paise.</summary>
public sealed record FoodOrderTermsDto(long MinimumOrderMinor, long DeliveryFeeMinor, string? CollectionInstructions);

/// <summary>Cash on delivery or at the counter. The maximum is in paise; null means no limit.</summary>
public sealed record FoodCashTermsDto(bool Enabled, long? MaximumMinor);

public sealed record FoodClosureDto(Guid Id, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, string? Reason);

/// <param name="IsPaused">Whether the pause is in force now. One whose time is over stays stored until somebody resumes.</param>
/// <param name="PausedAtUtc">Null if not paused.</param>
/// <param name="PausedUntilUtc">Null: until somebody resumes.</param>
/// <param name="Version">For pause and resume only.</param>
public sealed record FoodPauseDto(bool IsPaused, DateTimeOffset? PausedAtUtc, DateTimeOffset? PausedUntilUtc, string Version)
{
    internal static FoodPauseDto Of(FoodPauseDetails pause, DateTimeOffset now) =>
        new(pause.PausedAtUtc is not null && (pause.PausedUntilUtc is not { } until || now < until), pause.PausedAtUtc, pause.PausedUntilUtc, pause.ETag);
}

/// <summary>What the order rules say at this moment: <c>accepted</c> or the first obstacle, for example <c>licence_expired</c>.</summary>
/// <param name="IsDiscoverable">Whether customers can find the outlet. That is less than taking orders.</param>
/// <param name="Takeaway">For takeaway orders.</param>
/// <param name="Delivery">For delivery orders.</param>
public sealed record FoodOrderStateDto(bool IsDiscoverable, string Takeaway, string Delivery)
{
    internal static FoodOrderStateDto Of(OutletOperatingState state, DateTimeOffset now) => new(OrderAcceptance.IsDiscoverable(state),
        OrderAcceptance.Decide(state, FulfilmentType.Takeaway, now).Code, OrderAcceptance.Decide(state, FulfilmentType.Delivery, now).Code);
}

/// <summary>
/// What administrators and members see alike. Hours and services are null until they are set. <c>DeliveryPostalCodes</c> is where the outlet delivers: if it is
/// empty, nowhere, also if <c>Orders.Delivery</c> is <c>accepted</c>, because the order rules do not know the area.
/// </summary>
public sealed record FoodOutletCommonDto(
    string Kind, string Status, string BusinessStatus, FoodOutletProfileDto Profile, FoodServicesDto? Services, IReadOnlyList<FoodPeriodDto>? Hours, IReadOnlyList<FoodClosureDto> Closures,
    IReadOnlyList<string> DeliveryPostalCodes, FoodOrderTermsDto OrderTerms, FoodCashTermsDto CashOnDelivery, FoodPauseDto Pause, FoodOrderStateDto Orders)
{
    internal static FoodOutletCommonDto Of(FoodOutletDetails outlet, DateTimeOffset now)
    {
        var (state, profile) = (outlet.Operation, outlet.Profile);
        return new FoodOutletCommonDto(FoodCodes.Of(outlet.Kind), FoodCodes.Of(state.Outlet), FoodCodes.Of(state.Business),
            new FoodOutletProfileDto(profile.Name, profile.Description, profile.ContactPhone, profile.AddressLine1, profile.AddressLine2, profile.City, profile.State, profile.PostalCode,
                profile.Country, profile.Latitude, profile.Longitude, state.TimeZone.Id),
            state.Services is { } services ? new(services.DineIn, services.Takeaway, services.Delivery) : null,
            state.Hours is { } hours ? [.. hours.Periods.Select(period => new FoodPeriodDto(FoodCodes.Of(period.Day), Time(period.OpensAt), Time(period.ClosesAt)))] : null,
            [.. outlet.Closures.Select(closure => new FoodClosureDto(closure.Id, closure.StartsAtUtc, closure.EndsAtUtc, closure.Reason))],
            outlet.DeliveryArea.PostalCodes, new(outlet.Terms.MinimumOrder.MinorUnits, outlet.Terms.DeliveryFee.MinorUnits, outlet.Terms.CollectionInstructions),
            new(outlet.Terms.Cash.IsEnabled, outlet.Terms.Cash.Maximum?.MinorUnits), FoodPauseDto.Of(outlet.Pause, now), FoodOrderStateDto.Of(state, now));
    }

    private static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);
}

public sealed record AdminFoodVerifiedLicenceDto(string Number, DateOnly ExpiresOn, DateTimeOffset VerifiedAtUtc, Guid VerifiedByUserId);
public sealed record AdminFoodSubmittedLicenceDto(string Number, DateOnly ExpiresOn, DateTimeOffset SubmittedAtUtc, Guid SubmittedByUserId);
public sealed record FoodLicenceRefusalDto(string Reason, DateTimeOffset RefusedAtUtc)
{
    internal static FoodLicenceRefusalDto? Of(LicenceRefusal? refusal) => refusal is null ? null : new(refusal.Code, refusal.RefusedAtUtc);
}

/// <summary>Only <c>verified</c> counts for orders. The complete history, also who refused, is in the audit records.</summary>
public sealed record AdminFoodLicenceDto(AdminFoodVerifiedLicenceDto? Verified, AdminFoodSubmittedLicenceDto? Submitted, FoodLicenceRefusalDto? LastRefusal);

public sealed record AdminFoodOutletDto(Guid Id, Guid BusinessId, FoodOutletCommonDto Outlet, AdminFoodLicenceDto Licence, AdminFoodArchiveDto? Archive, string Version)
{
    internal static AdminFoodOutletDto Of(FoodOutletDetails outlet, DateTimeOffset now)
    {
        var licence = outlet.Operation.Licence;
        return new AdminFoodOutletDto(outlet.Id, outlet.BusinessId, FoodOutletCommonDto.Of(outlet, now),
            new AdminFoodLicenceDto(
                licence.Verified is { } verified ? new(verified.Licence.Number, verified.Licence.ExpiresOn, verified.VerifiedAtUtc, verified.VerifiedByUserId) : null,
                licence.Submitted is { } submitted ? new(submitted.Licence.Number, submitted.Licence.ExpiresOn, submitted.SubmittedAtUtc, submitted.SubmittedByUserId) : null,
                FoodLicenceRefusalDto.Of(licence.LastRefusal)),
            AdminFoodArchiveDto.Of(outlet.Operation.Archived), outlet.ETag);
    }
}

public sealed record PartnerFoodLicenceDocumentDto(string Number, DateOnly ExpiresOn);

/// <summary>Without the administrators and the times of their review.</summary>
public sealed record PartnerFoodLicenceDto(PartnerFoodLicenceDocumentDto? Verified, PartnerFoodLicenceDocumentDto? InReview, FoodLicenceRefusalDto? LastRefusal);

public sealed record PartnerFoodOutletDto(Guid Id, Guid BusinessId, FoodOutletCommonDto Outlet, PartnerFoodLicenceDto Licence, string Version)
{
    internal static PartnerFoodOutletDto Of(FoodOutletDetails outlet, DateTimeOffset now)
    {
        var licence = outlet.Operation.Licence;
        return new PartnerFoodOutletDto(outlet.Id, outlet.BusinessId, FoodOutletCommonDto.Of(outlet, now),
            new PartnerFoodLicenceDto(Document(licence.Verified?.Licence), Document(licence.Submitted?.Licence), FoodLicenceRefusalDto.Of(licence.LastRefusal)), outlet.ETag);
    }

    private static PartnerFoodLicenceDocumentDto? Document(FssaiLicence? licence) => licence is null ? null : new(licence.Number, licence.ExpiresOn);
}

/// <param name="IsArchived">Always false for partners, who never see an archived one.</param>
public sealed record FoodOutletListItemDto(
    Guid Id, Guid BusinessId, string Kind, string Name, string City, string Status, bool IsArchived, DateOnly? LicenceExpiresOn, bool LicenceInReview, bool IsPaused, string Version)
{
    internal static FoodOutletListItemDto Of(FoodOutletSummary outlet, DateTimeOffset now) => new(outlet.Id, outlet.BusinessId, FoodCodes.Of(outlet.Kind), outlet.Name, outlet.City,
        FoodCodes.Of(outlet.Status), outlet.IsArchived, outlet.LicenceExpiresOn, outlet.LicenceInReview,
        outlet.PausedAtUtc is not null && (outlet.PausedUntilUtc is not { } until || now < until), outlet.ETag);
}

// ---- members ----

/// <param name="Id">The membership, not the user.</param>
/// <param name="BusinessId">The business.</param>
/// <param name="UserId">The account.</param>
/// <param name="Role"><c>owner</c>, <c>manager</c> or <c>kitchen_staff</c>.</param>
/// <param name="IsActive">False after a revocation.</param>
/// <param name="AccountIsActive">Whether the user can sign in.</param>
/// <param name="OutletIds">Empty for an owner, who reaches every outlet.</param>
/// <param name="Version">Also covers the outlets.</param>
public sealed record FoodMemberDto(Guid Id, Guid BusinessId, Guid UserId, string Role, bool IsActive, bool AccountIsActive, IReadOnlyList<Guid> OutletIds, string Version)
{
    internal static FoodMemberDto Of(FoodMemberDetails member) =>
        new(member.Id, member.BusinessId, member.UserId, FoodCodes.Of(member.Role), member.IsActive, member.AccountIsActive, member.OutletIds, member.ETag);
}
