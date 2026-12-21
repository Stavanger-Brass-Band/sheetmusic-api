using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Organizations.Commands;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Organizations.Queries;
using SheetMusic.Api.Organizations.RequestModels;
using SheetMusic.Api.Organizations.ViewModels;
using SheetMusic.Api.Users.Authorization;
using System.Net;

namespace SheetMusic.Api.Organizations;

/// <summary>
/// Organization profile (name, short name, logo). Members of an organization can read it; Admins in the organization
/// can change it. Organizations the caller is not a member of are reported as 404. Creating organizations is
/// reserved for platform admins, which by itself gives no access to any organization's data.
/// </summary>
[ApiVersion("2.0")]
[Authorize]
[ApiController]
[Produces("application/json")]
public class OrganizationsController(IMediator mediator, IAuthorizationService authorizationService) : ControllerBase
{
    /// <summary>
    /// Create an organization. Platform admin only. The caller does not become a member of the new organization.
    /// </summary>
    /// <response code="201">The created organization</response>
    /// <response code="400">Invalid name, short name or slug</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    /// <response code="409">The slug is already used by another organization</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [HttpPost("organizations")]
    public async Task<ActionResult<ApiOrganization>> CreateOrganization([FromBody] CreateOrganizationRequest request)
    {
        var organization = await mediator.Send(new CreateOrganization(request));
        return StatusCode((int)HttpStatusCode.Created, new ApiOrganization(organization));
    }

    /// <summary>Get the profile of an organization the caller is a member of.</summary>
    /// <response code="200">The organization</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="404">Organization not found, or the caller is not a member</response>
    [HttpGet("organizations/{organizationId:guid}")]
    public async Task<ActionResult<ApiOrganization>> GetOrganization(Guid organizationId)
    {
        if (await AuthorizeAsync(organizationId, TenantRoleRequirement.Member) is { } denied)
            return denied;

        return new ApiOrganization(await mediator.Send(new GetOrganization(organizationId)));
    }

    /// <summary>Update an organization's name and short name. Requires Admin in the organization.</summary>
    /// <response code="200">The updated organization</response>
    /// <response code="400">Invalid name or short name</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is a member but not Admin in the organization</response>
    /// <response code="404">Organization not found, or the caller is not a member</response>
    [HttpPut("organizations/{organizationId:guid}")]
    public async Task<ActionResult<ApiOrganization>> UpdateOrganization(Guid organizationId, [FromBody] UpdateOrganizationRequest request)
    {
        if (await AuthorizeAdminAsync(organizationId) is { } denied)
            return denied;

        return new ApiOrganization(await mediator.Send(new UpdateOrganization(organizationId, request)));
    }

    /// <summary>Upload or replace an organization's logo (PNG, JPEG or WebP, at most 1 MB). Requires Admin in the organization.</summary>
    /// <response code="200">The organization with its new logo URL</response>
    /// <response code="400">The file is missing, empty, too large or not a supported image</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is a member but not Admin in the organization</response>
    /// <response code="404">Organization not found, or the caller is not a member</response>
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(OrganizationLogoFormat.MaxFileSize + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = OrganizationLogoFormat.MaxFileSize + 64 * 1024)]
    [HttpPut("organizations/{organizationId:guid}/logo")]
    public async Task<ActionResult<ApiOrganization>> UploadLogo(Guid organizationId, [FromForm] OrganizationLogoUploadRequest request, CancellationToken cancellationToken)
    {
        if (await AuthorizeAdminAsync(organizationId) is { } denied)
            return denied;

        if (request.File is null || request.File.Length == 0)
            throw new InvalidOrganizationLogoError("A non-empty logo file is required");
        if (request.File.Length > OrganizationLogoFormat.MaxFileSize)
            throw new InvalidOrganizationLogoError($"The logo must be at most {OrganizationLogoFormat.MaxFileSize} bytes");

        await using (var content = request.File.OpenReadStream())
            await mediator.Send(new UploadOrganizationLogo(organizationId, content), cancellationToken);

        return new ApiOrganization(await mediator.Send(new GetOrganization(organizationId), cancellationToken));
    }

    /// <summary>Get the logo of an organization the caller is a member of.</summary>
    /// <response code="200">The logo image</response>
    /// <response code="304">The cached logo is current</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="404">Organization or logo not found, or the caller is not a member</response>
    [HttpGet("organizations/{organizationId:guid}/logo")]
    public async Task<IActionResult> GetLogo(Guid organizationId, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(organizationId, TenantRoleRequirement.Member) is { } denied)
            return denied;

        var logo = await mediator.Send(new GetOrganizationLogo(organizationId), cancellationToken);
        var entityTag = new EntityTagHeaderValue($"\"{logo.Version}\"");
        if (Request.GetTypedHeaders().IfNoneMatch?.Any(tag => tag.Compare(entityTag, useStrongComparison: true)) == true)
        {
            await logo.Content.DisposeAsync();
            return StatusCode((int)HttpStatusCode.NotModified);
        }

        Response.GetTypedHeaders().ETag = entityTag;
        Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        return File(logo.Content, logo.ContentType);
    }

    /// <summary>Remove an organization's logo. Requires Admin in the organization.</summary>
    /// <response code="204">The logo was removed</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is a member but not Admin in the organization</response>
    /// <response code="404">Organization or logo not found, or the caller is not a member</response>
    [HttpDelete("organizations/{organizationId:guid}/logo")]
    public async Task<IActionResult> RemoveLogo(Guid organizationId, CancellationToken cancellationToken)
    {
        if (await AuthorizeAdminAsync(organizationId) is { } denied)
            return denied;

        await mediator.Send(new RemoveOrganizationLogo(organizationId), cancellationToken);
        return NoContent();
    }

    private Task<ActionResult?> AuthorizeAdminAsync(Guid organizationId) => AuthorizeAsync(organizationId, TenantRoleRequirement.Admin);

    private Task<ActionResult?> AuthorizeAsync(Guid organizationId, TenantRoleRequirement requirement) =>
        this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId), requirement, $"organizations/{organizationId}");
}
