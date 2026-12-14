using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Identity.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Users and their portal roles. ADMIN only. Changes need <c>If-Match</c> with the version returned
/// in the <c>ETag</c> header (or the <c>version</c> field), are audited, and apply on the affected
/// user's next request.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin")]
public sealed class AdminUsersController(IRoleManagementService roleManagement) : ControllerBase
{
    [HttpGet("roles")]
    [ProducesResponseType(typeof(IReadOnlyList<ManagedRoleDto>), StatusCodes.Status200OK)]
    public IActionResult GetRoles() => Ok(roleManagement.ListManageableRoles());

    [HttpGet("users")]
    [ProducesResponseType(typeof(AdminUserPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetUsers(
        [FromQuery] string? search,
        [FromQuery] string? role,
        [FromQuery] string? sort,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return Ok(await roleManagement.ListUsersAsync(AdminUserQuery.Create(page, pageSize, search, role, sort), cancellationToken));
        }
        catch (RoleManagementException exception) { return Problem(exception); }
    }

    [HttpGet("users/{userId:guid}")]
    [ProducesResponseType(typeof(AdminUserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetUser(Guid userId, CancellationToken cancellationToken)
    {
        var user = await roleManagement.GetUserAsync(userId, cancellationToken);
        if (user is null) return this.Problem("user_not_found", StatusCodes.Status404NotFound, "Role request could not be completed", "The user was not found.");
        return WithETag(user);
    }

    [HttpPut("users/{userId:guid}/roles/{roleCode}")]
    [ProducesResponseType(typeof(AdminUserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public async Task<IActionResult> AssignRole(Guid userId, string roleCode, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        try { return WithETag(await roleManagement.AssignRoleAsync(this.GetAuditActor(), userId, roleCode, ifMatch, cancellationToken)); }
        catch (RoleManagementException exception) { return Problem(exception); }
    }

    [HttpDelete("users/{userId:guid}/roles/{roleCode}")]
    [ProducesResponseType(typeof(AdminUserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public async Task<IActionResult> RemoveRole(Guid userId, string roleCode, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        try { return WithETag(await roleManagement.RemoveRoleAsync(this.GetAuditActor(), userId, roleCode, ifMatch, cancellationToken)); }
        catch (RoleManagementException exception) { return Problem(exception); }
    }

    private OkObjectResult WithETag(AdminUserDto user)
    {
        Response.Headers.ETag = $"\"{user.Version}\"";
        return Ok(user);
    }

    private ObjectResult Problem(RoleManagementException exception) =>
        this.Problem(exception.Code, exception.Status, "Role request could not be completed", exception.Message);
}
