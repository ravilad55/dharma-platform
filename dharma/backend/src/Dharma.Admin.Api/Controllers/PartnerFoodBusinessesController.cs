using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The food businesses of the signed-in partner (doc 29 §13). The policy only checks account and session; the services read the memberships on every
/// request. A business without an active membership of the caller answers 404 <c>business_not_found</c>, exactly like an unknown one, also to an
/// administrator. Approval and members belong to administrators and have no endpoint here.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.FoodPartner)]
[Route("api/v1/partner/food/businesses")]
[FoodBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
public sealed class PartnerFoodBusinessesController(IFoodPartnerService partners, IFoodOutletService outlets, TimeProvider clock) : ControllerBase
{
    /// <summary>Businesses and applications in which the caller is an active member, with the role in each.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<PartnerFoodBusinessDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> List(CancellationToken cancellationToken) =>
        this.RunAsync<IReadOnlyList<PartnerFoodBusinessDto>>(clock, async () => [.. (await partners.ListBusinessesAsync(User.GetUserId(), cancellationToken)).Select(PartnerFoodBusinessDto.Of)]);

    /// <summary>Status, and after a rejection its reason. Contact and tax number only for owners.</summary>
    [HttpGet("{businessId:guid}")]
    [ProducesResponseType(typeof(PartnerFoodBusinessDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid businessId, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => PartnerFoodBusinessDto.Of(await partners.GetBusinessAsync(User.GetUserId(), businessId, cancellationToken) ?? throw FoodEndpoint.BusinessNotFound()));

    /// <summary>
    /// An owner applies for another business, which then waits for approval. The caller becomes its owner; managers, kitchen staff and accounts without
    /// an active membership are 403 <c>permission_denied</c>. After a rejection, <c>previousBusinessId</c> names the rejected application,
    /// of which the caller must be an owner; one that was not rejected is 409 <c>previous_application_not_rejected</c>.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(PartnerFoodBusinessDto), StatusCodes.Status201Created)]
    public Task<IActionResult> Apply([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodApplicationRequest? request, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => PartnerFoodBusinessDto.Of(await partners.ApplyAsync(this.Actor(), (request ?? new(null, null, null, null, null, null)).ToInput(), cancellationToken)),
            location: business => $"/api/v1/partner/food/businesses/{business.Id}");

    /// <summary>For an owner all outlets, otherwise the assigned ones.</summary>
    [HttpGet("{businessId:guid}/outlets")]
    [ProducesResponseType(typeof(IReadOnlyList<FoodOutletListItemDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListOutlets(Guid businessId, CancellationToken cancellationToken) =>
        this.RunAsync<IReadOnlyList<FoodOutletListItemDto>>(clock, async () =>
            [.. (await partners.ListOutletsAsync(User.GetUserId(), businessId, cancellationToken) ?? throw FoodEndpoint.BusinessNotFound()).Select(outlet => FoodOutletListItemDto.Of(outlet, clock.GetUtcNow()))]);

    /// <summary>Only for owners (403 <c>permission_denied</c>). Starts as <c>draft</c>; an administrator checks and activates it.</summary>
    [HttpPost("{businessId:guid}/outlets")]
    [ProducesResponseType(typeof(PartnerFoodOutletDto), StatusCodes.Status201Created)]
    public Task<IActionResult> CreateOutlet(Guid businessId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodOutletRequest? request, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () =>
        {
            var input = request ?? throw FoodException.InvalidField("kind");
            return PartnerFoodOutletDto.Of(await outlets.CreateAsync(new FoodCaller(this.Actor(), IsAdministrator: false), businessId, input.ToKind(), input.ToProfile(), input.TimeZoneId!, cancellationToken), clock.GetUtcNow());
        }, outlet => outlet.Version, outlet => $"/api/v1/partner/food/outlets/{outlet.Id}");
}
