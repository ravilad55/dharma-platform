using Dharma.Api.Hosting;
using Dharma.Api.Poojas;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Controllers;

/// <summary>
/// The published catalogue of Poojas. Reading only: there is no choice of a Pandit, no booking and no payment here. Everybody can
/// read it without a sign-in (D17), within the limits of <see cref="PublicPoojaGuard"/>. Whatever is not published now is 404, without a reason, and everything is while the catalogue is
/// switched off (<c>PoojaCatalogue:Enabled</c>).
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/v1/poojas")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
public sealed class PoojasController(IPoojaCatalogue catalogue, PoojaCatalogueSwitch catalogueSwitch, PublicPoojaGuard guard) : ControllerBase
{
    private const string Title = "Pooja request could not be completed";

    /// <summary>The active categories, in order of display.</summary>
    [HttpGet("categories")]
    [ProducesResponseType(typeof(IReadOnlyList<PoojaCategoryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategories(CancellationToken cancellationToken)
    {
        if (!catalogueSwitch.IsOn) return Hidden();
        if (await guard.RefuseCatalogueAsync(this) is { } refusal) return refusal;
        return Ok((await catalogue.ListCategoriesAsync(cancellationToken)).Select(category => new PoojaCategoryDto(category.Id, category.Input.Name, category.Input.Description, category.PublishedPoojas)).ToArray());
    }

    /// <summary>In order of display. <c>search</c> looks in the name and the short description; <c>page</c> and <c>pageSize</c> (1–100).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(PoojaPageDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPoojas([FromQuery] string? search, [FromQuery] Guid? categoryId, [FromQuery] int page = 1, [FromQuery] int pageSize = PanditSearch.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        if (!catalogueSwitch.IsOn) return Hidden();
        if (await guard.RefuseCatalogueAsync(this) is { } refusal) return refusal;
        try
        {
            var found = await catalogue.ListAsync(PublishedPoojaQuery.Create(search, categoryId, page, pageSize), cancellationToken);
            return Ok(new PoojaPageDto([.. found.Items.Select(PoojaSummaryDto.Of)], found.Page, found.PageSize, found.TotalCount));
        }
        catch (PanditException invalid)
        {
            return this.Problem(invalid.Code, invalid.Status, Title, invalid.Message);
        }
    }

    [HttpGet("{poojaId:guid}")]
    [ProducesResponseType(typeof(PoojaDetailsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPooja(Guid poojaId, CancellationToken cancellationToken)
    {
        if (!catalogueSwitch.IsOn) return Hidden();
        if (await guard.RefuseCatalogueAsync(this) is { } refusal) return refusal;
        return await catalogue.FindAsync(poojaId, cancellationToken) is { } pooja ? Ok(PoojaDetailsDto.Of(pooja)) : Hidden();
    }

    private ObjectResult Hidden() => this.Problem("pooja_not_found", StatusCodes.Status404NotFound, Title, "This Pooja is not available.");
}

// What customers get. There is deliberately no status, no version, no note and nobody's id in it.

/// <param name="Id">For the filter of the list.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">Optional.</param>
/// <param name="PoojaCount">How many Poojas are in it.</param>
public sealed record PoojaCategoryDto(Guid Id, string Name, string? Description, int PoojaCount);

/// <param name="Id">The Pooja.</param>
/// <param name="CategoryId">Its category.</param>
/// <param name="CategoryName">Its name.</param>
/// <param name="Name">The name.</param>
/// <param name="ShortDescription">In one or two sentences.</param>
/// <param name="DurationMinutes">How long it takes.</param>
/// <param name="RequiredPandits">How many Pandits perform it.</param>
/// <param name="BasePriceMinor">Paise, for the whole Pooja with all its Pandits.</param>
/// <param name="HasOptionalCharges">Whether something can be added for an additional charge. The base price holds everything else.</param>
/// <param name="Currency">Always <c>INR</c>.</param>
public sealed record PoojaSummaryDto(Guid Id, Guid CategoryId, string CategoryName, string Name, string ShortDescription, int DurationMinutes, int RequiredPandits, long BasePriceMinor, bool HasOptionalCharges, string Currency)
{
    internal static PoojaSummaryDto Of(PublishedPooja pooja)
    {
        var content = pooja.Revision.Content;
        return new PoojaSummaryDto(pooja.Id, content.CategoryId, pooja.CategoryName, content.Name, content.ShortDescription, content.DurationMinutes, content.RequiredPandits, content.BasePriceMinor, content.Charges.Count > 0, "INR");
    }
}

public sealed record PoojaPageDto(IReadOnlyList<PoojaSummaryDto> Items, int Page, int PageSize, int TotalCount);

/// <param name="Id">The charge.</param>
/// <param name="Name">What it is.</param>
/// <param name="Description">What it is for.</param>
/// <param name="AmountMinor">Paise. Only if the customer chooses it.</param>
public sealed record PoojaChargeDto(Guid Id, string Name, string Description, long AmountMinor);

/// <param name="Name">What is needed.</param>
/// <param name="Description">Optional.</param>
/// <param name="Quantity">Optional.</param>
/// <param name="Unit">Of the quantity.</param>
/// <param name="IsMandatory">Otherwise it is optional.</param>
/// <param name="SuppliedBy"><c>customer</c>, <c>dharma</c> or <c>pandit</c>.</param>
/// <param name="ProductId">A product that customers can see in the shop now. Price and stock are those of the shop at that moment.</param>
public sealed record PoojaSamagriItemDto(string Name, string? Description, decimal? Quantity, string? Unit, bool IsMandatory, string SuppliedBy, Guid? ProductId);

/// <param name="Id">The Pooja.</param>
/// <param name="RevisionId">Exactly this content. It never changes, so a later booking can name it.</param>
/// <param name="CategoryId">Its category.</param>
/// <param name="CategoryName">Its name.</param>
/// <param name="Name">The name.</param>
/// <param name="ShortDescription">In one or two sentences.</param>
/// <param name="Description">The whole description.</param>
/// <param name="Instructions">What to prepare.</param>
/// <param name="LocationNotes">What the place must offer.</param>
/// <param name="DurationMinutes">How long it takes.</param>
/// <param name="RequiredPandits">How many Pandits perform it.</param>
/// <param name="Languages">Possible languages. May be empty.</param>
/// <param name="BasePriceMinor">Paise, for the whole Pooja with all its Pandits.</param>
/// <param name="Currency">Always <c>INR</c>.</param>
/// <param name="OptionalCharges">What the customer may add.</param>
/// <param name="SamagriArrangement">Who arranges the samagri in general: <c>customer</c>, <c>dharma</c> or <c>pandit</c>.</param>
/// <param name="Samagri">The checklist.</param>
public sealed record PoojaDetailsDto(Guid Id, Guid RevisionId, Guid CategoryId, string CategoryName, string Name, string ShortDescription, string Description, string? Instructions, string? LocationNotes, int DurationMinutes,
    int RequiredPandits, IReadOnlyList<string> Languages, long BasePriceMinor, string Currency, IReadOnlyList<PoojaChargeDto> OptionalCharges, string SamagriArrangement, IReadOnlyList<PoojaSamagriItemDto> Samagri)
{
    internal static PoojaDetailsDto Of(PublishedPooja pooja)
    {
        var content = pooja.Revision.Content;
        return new PoojaDetailsDto(pooja.Id, pooja.Revision.Id, content.CategoryId, pooja.CategoryName, content.Name, content.ShortDescription, content.Description, content.Instructions, content.LocationNotes,
            content.DurationMinutes, content.RequiredPandits, content.Languages, content.BasePriceMinor, "INR", [.. content.Charges.Select(charge => new PoojaChargeDto(charge.Id, charge.Name, charge.Description, charge.AmountMinor))],
            PoojaCodes.Of(content.SamagriArrangement),
            [
                .. content.Samagri.Select(item => new PoojaSamagriItemDto(item.Name, item.Description, item.Quantity, item.Unit, item.IsMandatory, PoojaCodes.Of(item.SuppliedBy),
                    item.ProductId is { } id && pooja.ProductsOnSale.Contains(id) ? id : null))
            ]);
    }
}
