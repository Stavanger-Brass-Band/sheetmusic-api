using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SheetMusic.Api.Audit.Queries;
using SheetMusic.Api.Audit.RequestModels;
using SheetMusic.Api.Audit.ViewModels;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit;

/// <summary>
/// Reads the audit log, newest first (#601). The log is append-only: there are no endpoints that write or delete
/// events.
/// </summary>
[ApiVersion("2.0")]
[Authorize]
[ApiController]
[Produces("application/json")]
public class AuditEventsController(IMediator mediator, IAuthorizationService authorizationService) : ControllerBase
{
    /// <summary>The audit events of one organization. Requires Admin in the organization.</summary>
    /// <param name="organizationId">The organization id</param>
    /// <param name="filter">Filters and paging</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">A page of events</response>
    /// <response code="400">Invalid filter, cursor or limit</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is a member but not Admin in the organization</response>
    /// <response code="404">Organization not found, or the caller is not a member</response>
    [HttpGet("organizations/{organizationId:guid}/audit-events")]
    [ProducesResponseType<ApiAuditEventPage>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiAuditEventPage>> GetOrganizationAuditEvents(Guid organizationId,
        [FromQuery] AuditEventFilter filter, CancellationToken cancellationToken)
    {
        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId),
                TenantRoleRequirement.Admin, $"organizations/{organizationId}") is { } denied)
            return denied;

        if (!IsValid(filter))
            return ValidationProblem(ModelState);

        return await mediator.Send(new GetOrganizationAuditEvents(organizationId, filter), cancellationToken);
    }

    /// <summary>
    /// Platform and account events (those of no organization, such as sign-ins) and platform-admin actions on
    /// organizations. Platform admin only. Other activity inside an organization is not included.
    /// </summary>
    /// <param name="filter">Filters and paging</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">A page of events</response>
    /// <response code="400">Invalid filter, cursor or limit</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [HttpGet("platform/audit-events")]
    [ProducesResponseType<ApiAuditEventPage>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiAuditEventPage>> GetPlatformAuditEvents([FromQuery] AuditEventFilter filter,
        CancellationToken cancellationToken)
    {
        if (!IsValid(filter))
            return ValidationProblem(ModelState);

        return await mediator.Send(new GetPlatformAuditEvents(filter), cancellationToken);
    }

    // Checked here because DataAnnotations validation is off (#613).
    private bool IsValid(AuditEventFilter filter)
    {
        if (filter.Limit is < 1 or > AuditEventFilter.MaxLimit)
            ModelState.AddModelError("limit", $"limit must be between 1 and {AuditEventFilter.MaxLimit}");
        if (filter.From >= filter.To)
            ModelState.AddModelError("from", "from must be before to");
        if (filter.Outcome is { } outcome && !Enum.IsDefined(outcome))
            ModelState.AddModelError("outcome", "outcome must be Succeeded, Refused or Failed");
        if (filter.After is not null && !AuditEventCursor.TryParse(filter.After, out _))
            ModelState.AddModelError("after", "after must be the nextCursor of a previous page");

        return ModelState.IsValid;
    }
}
