using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Commands;
using SheetMusic.Api.Organizations.Queries;
using SheetMusic.Api.Organizations.RequestModels;
using SheetMusic.Api.Organizations.ViewModels;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations;

/// <summary>
/// Bands in an organization. Organizations the caller is not a member of are reported as 404.
/// Creating, updating and deleting bands requires Admin in the organization. Only a band without projects and members
/// can be deleted; set Inactive to retire a band that has history.
/// </summary>
[ApiVersion("2.0")]
[Authorize]
[ApiController]
[Produces("application/json")]
public class OrganizationBandsController(IMediator mediator, IAuthorizationService authorizationService, ITenantContext tenant) : ControllerBase
{
    /// <summary>
    /// Gets the bands in the organization, ordered by sort order. Inactive bands are included and flagged.
    /// Requires membership in the organization.
    /// </summary>
    /// <param name="organizationId">The organization id</param>
    /// <response code="200">The organization's bands</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="404">Organization not found among the caller's organizations</response>
    [HttpGet("organizations/{organizationId:guid}/bands")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<List<ApiBand>>> GetBands(Guid organizationId)
    {
        if (!tenant.OrganizationIds.Contains(organizationId))
            throw new NotFoundError($"organizations/{organizationId}");

        var bands = await mediator.Send(new GetBandsInOrganization(organizationId));

        return bands.Select(b => new ApiBand(b)).ToList();
    }

    /// <summary>
    /// Creates a band in the organization. Requires Admin in the organization.
    /// </summary>
    /// <param name="organizationId">The organization id</param>
    /// <param name="request">Details about the new band</param>
    /// <response code="201">The created band</response>
    /// <response code="400">Invalid input</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">User is not Admin in the organization</response>
    /// <response code="404">Organization not found among the caller's organizations</response>
    /// <response code="409">A band with the same name already exists in the organization</response>
    [Authorize(AuthPolicy.Admin)]
    [HttpPost("organizations/{organizationId:guid}/bands")]
    [ProducesResponseType(typeof(ApiBand), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiBand>> AddBand(Guid organizationId, BandRequest request)
    {
        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId), TenantRoleRequirement.Admin, $"organizations/{organizationId}") is { } denied)
            return denied;

        var band = await mediator.Send(new AddBand(organizationId, request));

        return Created($"organizations/{organizationId}/bands/{band.Id}", new ApiBand(band));
    }

    /// <summary>
    /// Updates name, short name, sort order and inactive flag of a band. Requires Admin in the organization.
    /// </summary>
    /// <param name="organizationId">The organization id</param>
    /// <param name="bandId">The band id</param>
    /// <param name="request">Updated band details</param>
    /// <response code="200">The updated band</response>
    /// <response code="400">Invalid input</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">User is not Admin in the organization</response>
    /// <response code="404">Organization or band not found</response>
    /// <response code="409">A band with the same name already exists in the organization</response>
    [Authorize(AuthPolicy.Admin)]
    [HttpPut("organizations/{organizationId:guid}/bands/{bandId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiBand>> UpdateBand(Guid organizationId, Guid bandId, BandRequest request)
    {
        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId), TenantRoleRequirement.Admin, $"organizations/{organizationId}") is { } denied)
            return denied;

        var band = await mediator.Send(new UpdateBand(organizationId, bandId, request));

        return new ApiBand(band);
    }

    /// <summary>
    /// Permanently deletes a band without projects and members. Requires Admin in the organization.
    /// </summary>
    /// <param name="organizationId">The organization id</param>
    /// <param name="bandId">The band id</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">The band was deleted</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">User is not Admin in the organization</response>
    /// <response code="404">Organization or band not found</response>
    /// <response code="409">The band is not empty; the problem detail lists what is still there</response>
    [Authorize(AuthPolicy.Admin)]
    [HttpDelete("organizations/{organizationId:guid}/bands/{bandId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteBand(Guid organizationId, Guid bandId, CancellationToken cancellationToken)
    {
        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId), TenantRoleRequirement.Admin, $"organizations/{organizationId}") is { } denied)
            return denied;

        await mediator.Send(new DeleteBand(organizationId, bandId), cancellationToken);

        return NoContent();
    }
}
