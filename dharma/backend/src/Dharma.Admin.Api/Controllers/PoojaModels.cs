using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Admin.Api.Controllers;

// Requests and answers of the Pooja catalogue for administrators. What customers get has types of its own in the customer API. Amounts are in
// paise. A field named version holds the value for If-Match.

// ---- requests: every field is optional here, so that a missing one is answered with its name ----

public sealed record PoojaCategoryRequest(string? Name, string? Description, int? DisplayOrder)
{
    internal PoojaCategoryInput ToInput() => new(Name!, Description, PoojaRequest.Need(DisplayOrder, "displayOrder"));
}

public sealed record PoojaChargeRequest(string? Name, string? Description, long? AmountMinor);

/// <param name="Name">Required.</param>
/// <param name="Description">Optional.</param>
/// <param name="Quantity">Optional, up to three decimals.</param>
/// <param name="Unit">Only with a quantity.</param>
/// <param name="IsMandatory">Required.</param>
/// <param name="SuppliedBy"><c>customer</c>, <c>dharma</c> or <c>pandit</c>.</param>
/// <param name="ProductId">Optional: a product of the Pooja Samagri shop.</param>
public sealed record PoojaSamagriItemRequest(string? Name, string? Description, decimal? Quantity, string? Unit, bool? IsMandatory, string? SuppliedBy, Guid? ProductId);

/// <summary>The whole content of a revision, with charges and checklist in the order of display. What is missing here is missing afterwards.</summary>
public sealed record PoojaContentRequest(Guid? CategoryId, string? Name, string? ShortDescription, string? Description, string? Instructions, string? LocationNotes, int? DurationMinutes, int? RequiredPandits,
    IReadOnlyList<string>? Languages, long? BasePriceMinor, IReadOnlyList<PoojaChargeRequest?>? Charges, string? SamagriArrangement, IReadOnlyList<PoojaSamagriItemRequest?>? Samagri, int? DisplayOrder)
{
    internal PoojaContent ToInput() => new(PoojaRequest.Need(CategoryId, "categoryId"), Name!, ShortDescription!, Description!, Instructions, LocationNotes, PoojaRequest.Need(DurationMinutes, "durationMinutes"),
        PoojaRequest.Need(RequiredPandits, "requiredPandits"), Languages ?? [], PoojaRequest.Need(BasePriceMinor, "basePriceMinor"),
        [.. (Charges ?? []).Select((charge, index) => new PoojaCharge(charge?.Name!, charge?.Description!, PoojaRequest.Need(charge?.AmountMinor, $"charges[{index}].amountMinor")))],
        PoojaRequest.Supplier(SamagriArrangement, "samagriArrangement"),
        [
            .. (Samagri ?? []).Select((item, index) => new PoojaSamagriItem(item?.Name!, item?.Description, item?.Quantity, item?.Unit, PoojaRequest.Need(item?.IsMandatory, $"samagri[{index}].isMandatory"),
                PoojaRequest.Supplier(item?.SuppliedBy, $"samagri[{index}].suppliedBy"), item?.ProductId))
        ], PoojaRequest.Need(DisplayOrder, "displayOrder"));
}

public sealed record PoojaNoteRequest(string? Note);

/// <param name="RevisionNumber">The revision that was looked at: the approved one, or the released one of an unpublished Pooja.</param>
public sealed record PoojaPublishRequest(int? RevisionNumber);

internal static class PoojaRequest
{
    public static T Need<T>(T? value, string field) where T : struct => value ?? throw Missing(field);

    public static SamagriSupplier Supplier(string? code, string field) => PanditCodes.Find<SamagriSupplier>(code, PoojaCodes.Of) ?? throw Missing(field);

    public static PanditException Missing(string field) => new("pooja_request_invalid", StatusCodes.Status400BadRequest, $"The field {field} is missing or invalid.", audited: false, field: field);
}

// ---- answers ----

/// <param name="Id">The category.</param>
/// <param name="Name">Unique.</param>
/// <param name="Description">Optional.</param>
/// <param name="DisplayOrder">Small numbers first.</param>
/// <param name="IsActive">Customers see an inactive one and its Poojas nowhere.</param>
/// <param name="PublishedPoojas">How many published Poojas are in it.</param>
/// <param name="UpdatedAtUtc">The last change.</param>
/// <param name="Version">For changes.</param>
public sealed record AdminPoojaCategoryDto(Guid Id, string Name, string? Description, int DisplayOrder, bool IsActive, int PublishedPoojas, DateTimeOffset UpdatedAtUtc, string Version)
{
    internal static AdminPoojaCategoryDto Of(PoojaCategory category) =>
        new(category.Id, category.Input.Name, category.Input.Description, category.Input.DisplayOrder, category.IsActive, category.PublishedPoojas, category.UpdatedAtUtc, PoojaETag.Category(category.Version));
}

public sealed record AdminPoojaChargeDto(string Name, string Description, long AmountMinor);

/// <param name="Id">The product.</param>
/// <param name="Name">Its present name.</param>
/// <param name="ShopName">Who sells it.</param>
/// <param name="IsVisibleToCustomers">Whether customers find it in the shop now. While they do not, the checklist shows them the item without the product.</param>
public sealed record AdminPoojaProductDto(Guid Id, string Name, string ShopName, bool IsVisibleToCustomers);

public sealed record AdminPoojaSamagriItemDto(string Name, string? Description, decimal? Quantity, string? Unit, bool IsMandatory, string SuppliedBy, AdminPoojaProductDto? Product);

/// <param name="Id">The revision.</param>
/// <param name="Number">From 1 on.</param>
/// <param name="Status"><c>draft</c>, <c>pending_approval</c>, <c>rejected</c>, <c>approved</c> or <c>released</c>.</param>
/// <param name="CategoryId">The category.</param>
/// <param name="Name">The name.</param>
/// <param name="ShortDescription">For lists.</param>
/// <param name="Description">The whole description.</param>
/// <param name="Instructions">What the customer prepares.</param>
/// <param name="LocationNotes">What the place must offer.</param>
/// <param name="DurationMinutes">In steps of 15.</param>
/// <param name="RequiredPandits">At least one.</param>
/// <param name="Languages">Possible languages.</param>
/// <param name="BasePriceMinor">Paise, for the whole Pooja.</param>
/// <param name="Currency">Always <c>INR</c>.</param>
/// <param name="Charges">What the customer may add, in order.</param>
/// <param name="SamagriArrangement"><c>customer</c>, <c>dharma</c> or <c>pandit</c>.</param>
/// <param name="Samagri">The checklist, in order.</param>
/// <param name="DisplayOrder">Small numbers first.</param>
/// <param name="CreatedByUserId">Who began this revision.</param>
/// <param name="UpdatedAtUtc">The last change of content or status.</param>
public sealed record AdminPoojaRevisionDto(Guid Id, int Number, string Status, Guid CategoryId, string Name, string ShortDescription, string Description, string? Instructions, string? LocationNotes, int DurationMinutes,
    int RequiredPandits, IReadOnlyList<string> Languages, long BasePriceMinor, string Currency, IReadOnlyList<AdminPoojaChargeDto> Charges, string SamagriArrangement, IReadOnlyList<AdminPoojaSamagriItemDto> Samagri,
    int DisplayOrder, Guid CreatedByUserId, DateTimeOffset UpdatedAtUtc)
{
    internal static AdminPoojaRevisionDto Of(PoojaRevision revision, IReadOnlyDictionary<Guid, RetailProductReference> products)
    {
        var content = revision.Content;
        return new AdminPoojaRevisionDto(revision.Id, revision.Number, PoojaCodes.Of(revision.Status), content.CategoryId, content.Name, content.ShortDescription, content.Description, content.Instructions, content.LocationNotes,
            content.DurationMinutes, content.RequiredPandits, content.Languages, content.BasePriceMinor, "INR", [.. content.Charges.Select(charge => new AdminPoojaChargeDto(charge.Name, charge.Description, charge.AmountMinor))],
            PoojaCodes.Of(content.SamagriArrangement),
            [
                .. content.Samagri.Select(item => new AdminPoojaSamagriItemDto(item.Name, item.Description, item.Quantity, item.Unit, item.IsMandatory, PoojaCodes.Of(item.SuppliedBy),
                    item.ProductId is { } id && products.TryGetValue(id, out var product) ? new AdminPoojaProductDto(product.Id, product.Name, product.ShopName, product.IsVisibleToCustomers) : null))
            ], content.DisplayOrder, revision.CreatedByUserId, revision.UpdatedAtUtc);
    }
}

/// <param name="Id">The Pooja.</param>
/// <param name="Publication"><c>never_published</c>, <c>published</c>, <c>unpublished</c> or <c>archived</c>.</param>
/// <param name="Live">The latest released revision. Customers see it only while the publication is <c>published</c> and its category is active.</param>
/// <param name="Working">The revision that is being worked on. Customers never see it.</param>
/// <param name="CreatedAtUtc">When it was created.</param>
/// <param name="Version">For every change of this Pooja.</param>
public sealed record AdminPoojaDto(Guid Id, string Publication, AdminPoojaRevisionDto? Live, AdminPoojaRevisionDto? Working, DateTimeOffset CreatedAtUtc, string Version)
{
    internal static AdminPoojaDto Of(PoojaDetails pooja, IReadOnlyDictionary<Guid, RetailProductReference> products) => new(pooja.Id, PoojaCodes.Of(pooja.Life.Publication),
        pooja.Live is { } live ? AdminPoojaRevisionDto.Of(live, products) : null, pooja.Working is { } working ? AdminPoojaRevisionDto.Of(working, products) : null, pooja.CreatedAtUtc, PoojaETag.Pooja(pooja.Version));
}

/// <summary>Name, category and figures are those of the latest revision, also if customers still see an earlier one.</summary>
/// <param name="Id">The Pooja.</param>
/// <param name="Name">The name.</param>
/// <param name="CategoryId">The category.</param>
/// <param name="Publication">See <see cref="AdminPoojaDto"/>.</param>
/// <param name="RevisionStatus">See <see cref="AdminPoojaRevisionDto"/>.</param>
/// <param name="LiveRevisionNumber">The latest released revision, or null.</param>
/// <param name="LastRevisionNumber">The latest revision.</param>
/// <param name="DurationMinutes">Its duration.</param>
/// <param name="RequiredPandits">Its number of Pandits.</param>
/// <param name="BasePriceMinor">Its price in paise.</param>
/// <param name="UpdatedAtUtc">The last change.</param>
public sealed record AdminPoojaListItemDto(Guid Id, string Name, Guid CategoryId, string Publication, string RevisionStatus, int? LiveRevisionNumber, int LastRevisionNumber, int DurationMinutes, int RequiredPandits,
    long BasePriceMinor, DateTimeOffset UpdatedAtUtc);

public sealed record AdminPoojaPageDto(IReadOnlyList<AdminPoojaListItemDto> Items, int Page, int PageSize, int TotalCount)
{
    internal static AdminPoojaPageDto Of(PoojaSearchPage page) => new(
        [
            .. page.Items.Select(item => new AdminPoojaListItemDto(item.Id, item.Name, item.CategoryId, PoojaCodes.Of(item.Life.Publication), PoojaCodes.Of(item.Life.LastStatus),
                item.Life.LiveNumber == 0 ? null : item.Life.LiveNumber, item.Life.LastNumber, item.DurationMinutes, item.RequiredPandits, item.BasePriceMinor, item.UpdatedAtUtc))
        ], page.Page, page.PageSize, page.TotalCount);
}

/// <param name="Step"><c>created</c>, <c>revision_started</c>, <c>submitted</c>, <c>withdrawn</c>, <c>approved</c>, <c>rejected</c>, <c>published</c>, <c>unpublished</c> or <c>archived</c>.</param>
/// <param name="RevisionNumber">The revision it was about.</param>
/// <param name="Note">Internal.</param>
/// <param name="ByUserId">The administrator.</param>
/// <param name="AtUtc">When.</param>
public sealed record AdminPoojaEventDto(string Step, int RevisionNumber, string? Note, Guid ByUserId, DateTimeOffset AtUtc)
{
    internal static AdminPoojaEventDto Of(PoojaEvent entry) => new(PoojaCodes.Of(entry.Step), entry.RevisionNumber, entry.Note, entry.ByUserId, entry.AtUtc);
}
