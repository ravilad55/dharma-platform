using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Pandit.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The own provider of the signed-in Pandit, read-only. The policy only checks account and session; the service reads the membership on every
/// request. A Pandit without an active membership of the caller answers 404 <c>pandit_not_found</c>, exactly like an unknown one, also to an
/// administrator. Creating, verifying and activating belong to administrators and have no endpoint here.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.PanditPartner)]
[Route("api/v1/partner/pandits")]
[PanditBindingErrors]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class PartnerPanditsController(IPanditPartnerService partners) : ControllerBase
{
    /// <summary>Empty for an account that is no Pandit.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<PartnerPanditDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> List(CancellationToken cancellationToken) =>
        this.RunPanditAsync<IReadOnlyList<PartnerPanditDto>>(async () => [.. (await partners.ListAsync(User.GetUserId(), cancellationToken)).Select(PartnerPanditDto.Of)]);

    [HttpGet("{panditId:guid}")]
    [ProducesResponseType(typeof(PartnerPanditDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Get(Guid panditId, CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => PartnerPanditDto.Of(await partners.FindAsync(User.GetUserId(), panditId, cancellationToken) ?? throw PanditException.NotFound()));
}
