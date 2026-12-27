using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Identity.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Admin portal sign-in. Uses the shared Identity OTP implementation in admin mode: codes go only to
/// existing, active ADMIN or POOJA_SHOP accounts and active members of a food business, nobody is ever registered, and every token issued
/// here carries the admin audience and an admin-only refresh token.
/// </summary>
[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(IAuthService authService) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost("request-otp")]
    [ProducesResponseType(typeof(OtpRequestResult), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestOtp(OtpRequest request, CancellationToken cancellationToken)
    {
        try { return Accepted(await authService.RequestAdminOtpAsync(request, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken)); }
        catch (AuthException exception) { return this.AuthProblem(exception); }
    }

    [AllowAnonymous]
    [HttpPost("verify-otp")]
    [ProducesResponseType(typeof(AuthSession), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> VerifyOtp(VerifyOtpRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await authService.VerifyAdminOtpAsync(request, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken)); }
        catch (AuthException exception) { return this.AuthProblem(exception); }
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(AuthSession), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(RefreshRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await authService.RefreshAsync(request, cancellationToken)); }
        catch (AuthException exception) { return this.AuthProblem(exception); }
    }

    [Authorize(Policy = AdminAuthorization.ActiveSession)]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Logout(LogoutRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await authService.LogoutAsync(User.GetUserId(), request, cancellationToken);
            return NoContent();
        }
        catch (AuthException exception) { return this.AuthProblem(exception); }
    }

    [Authorize(Policy = AdminAuthorization.PortalUser)]
    [HttpGet("me")]
    [ProducesResponseType(typeof(CurrentUser), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        try { return Ok(await authService.GetCurrentUserAsync(User.GetUserId(), User.GetSessionId(), cancellationToken)); }
        catch (AuthException exception) { return this.AuthProblem(exception); }
    }
}
