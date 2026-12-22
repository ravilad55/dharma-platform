using Dharma.Api.Hosting;
using Dharma.Identity.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Admin portal sign-in with a username and password: the portal's default method. ADMIN accounts
/// only; the OTP sign-in in <see cref="AuthController"/> stays available to ADMIN and POOJA_SHOP
/// accounts and is not changed. A successful sign-in returns the same <see cref="AuthSession"/> as
/// <c>verify-otp</c>, so refresh, logout and <c>me</c> work the same for both methods.
/// </summary>
[ApiController]
[Route("api/v1/auth/admin")]
public sealed class AdminPasswordLoginController(IAdminPasswordAuthService passwordAuth) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost("login")]
    [ProducesResponseType(typeof(AuthSession), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login(AdminPasswordLoginRequest request, CancellationToken cancellationToken)
    {
        // The response must not be cached anywhere: it carries the tokens.
        Response.Headers.CacheControl = "no-store";
        try { return Ok(await passwordAuth.LoginAsync(request, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken)); }
        catch (AuthException exception) { return this.AuthProblem(exception); }
    }
}
