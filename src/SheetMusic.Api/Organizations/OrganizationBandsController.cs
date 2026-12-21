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
/// Creating and updating bands requires Admin in the organization. Bands are never hard-deleted; set Inactive instead.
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
    [Authorize(AuthPolicy.Admin)]
    [HttpPost("organizations/{organizationId:guid}/bands")]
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
    [Authorize(AuthPolicy.Admin)]
    [HttpPut("organizations/{organizationId:guid}/bands/{bandId:guid}")]
    public async Task<ActionResult<ApiBand>> UpdateBand(Guid organizationId, Guid bandId, BandRequest request)
    {
        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId), TenantRoleRequirement.Admin, $"organizations/{organizationId}") is { } denied)
            return denied;

        var band = await mediator.Send(new UpdateBand(organizationId, bandId, request));

        return new ApiBand(band);
    }
}
