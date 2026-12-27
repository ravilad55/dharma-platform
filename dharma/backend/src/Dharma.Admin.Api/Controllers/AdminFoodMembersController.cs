using Dharma.Admin.Api.Authorization;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The members of a food business, ADMIN only (doc 29 §13). A role here is valid in this business only and never makes an administrator. Every
/// change except a new member needs <c>If-Match</c> with the member's version. A change that leaves no owner who can sign in is 409
/// <c>last_owner</c>. It has effect with the member's next request.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/food/businesses/{businessId:guid}/members")]
[FoodBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminFoodMembersController(IFoodMemberService members, IFoodBusinessService businesses, TimeProvider clock) : ControllerBase
{
    /// <summary>With their outlets, also revoked ones.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<FoodMemberDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> List(Guid businessId, CancellationToken cancellationToken) =>
        this.RunAsync<IReadOnlyList<FoodMemberDto>>(clock, async () =>
        {
            if (await businesses.GetAsync(businessId, cancellationToken) is null) throw FoodEndpoint.BusinessNotFound();
            return [.. (await members.ListAsync(businessId, cancellationToken)).Select(FoodMemberDto.Of)];
        });

    /// <summary>An existing, active account. Somebody who is or was a member already is 409 <c>member_exists</c>.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(FoodMemberDto), StatusCodes.Status201Created)]
    public Task<IActionResult> Add(Guid businessId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMemberRequest? request, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => FoodMemberDto.Of(await members.AddAsync(this.Actor(), businessId, FoodRequest.Id(request?.UserId, "userId"), FoodRequest.Role(request?.Role),
                FoodRequest.OutletIds(request?.OutletIds ?? []), cancellationToken)),
            member => member.Version, member => $"/api/v1/admin/food/businesses/{businessId}/members");

    /// <summary>A new owner loses the outlet assignments, because an owner reaches every outlet.</summary>
    [HttpPut("{membershipId:guid}/role")]
    [ProducesResponseType(typeof(FoodMemberDto), StatusCodes.Status200OK)]
    public Task<IActionResult> ChangeRole(Guid businessId, Guid membershipId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodRoleRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => members.ChangeRoleAsync(this.Actor(), businessId, membershipId, FoodRequest.Role(request?.Role), ifMatch, cancellationToken));

    /// <summary>Replaces the outlets of a manager or of kitchen staff. One that does not belong to this business is 404 <c>outlet_not_found</c>.</summary>
    [HttpPut("{membershipId:guid}/outlets")]
    [ProducesResponseType(typeof(FoodMemberDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AssignOutlets(Guid businessId, Guid membershipId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMemberOutletsRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => members.AssignOutletsAsync(this.Actor(), businessId, membershipId, FoodRequest.OutletIds(request?.OutletIds), ifMatch, cancellationToken));

    /// <summary>From the owner of the route to another active member, in one change. Answers with the new owner.</summary>
    [HttpPost("{membershipId:guid}/transfer-ownership")]
    [ProducesResponseType(typeof(FoodMemberDto), StatusCodes.Status200OK)]
    public Task<IActionResult> TransferOwnership(Guid businessId, Guid membershipId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodTransferRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => members.TransferOwnershipAsync(this.Actor(), businessId, membershipId, FoodRequest.Id(request?.ToMembershipId, "toMembershipId"),
            (request ?? new(null, null)).ToRole(), ifMatch, cancellationToken));

    /// <summary>Deletes the outlet assignments. The membership is kept as revoked.</summary>
    [HttpPost("{membershipId:guid}/revoke")]
    [ProducesResponseType(typeof(FoodMemberDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Revoke(Guid businessId, Guid membershipId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => members.RevokeAsync(this.Actor(), businessId, membershipId, ifMatch, cancellationToken));

    /// <summary>With the earlier role, but without outlets.</summary>
    [HttpPost("{membershipId:guid}/restore")]
    [ProducesResponseType(typeof(FoodMemberDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Restore(Guid businessId, Guid membershipId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ChangeAsync(() => members.RestoreAsync(this.Actor(), businessId, membershipId, ifMatch, cancellationToken));

    private Task<IActionResult> ChangeAsync(Func<Task<FoodMemberDetails>> change) => this.RunAsync(clock, async () => FoodMemberDto.Of(await change()), member => member.Version);
}
