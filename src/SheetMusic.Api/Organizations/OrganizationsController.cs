using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;
using SheetMusic.Api.Configuration;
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
/// can change it. Organizations the caller is not a member of are reported as 404. Creating, deactivating, activating
/// and deleting organizations, and appointing or reactivating an Admin where there is no active one, is reserved for
/// platform admins, which by itself gives no access to any organization's data. The by-slug endpoints are the only anonymous ones: they expose the public
/// profile and logo for the login page (#518).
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
    [ProducesResponseType<ApiOrganization>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiOrganization>> CreateOrganization([FromBody] CreateOrganizationRequest request)
    {
        var organization = await mediator.Send(new CreateOrganization(request));
        return StatusCode((int)HttpStatusCode.Created, new ApiOrganization(organization));
    }

    /// <summary>
    /// Appoint an Admin of an organization without an active Admin: typically the first one, right after creating it,
    /// or a replacement when all its Admins are inactive. Platform admin only. While the organization has an active
    /// Admin who has set a password, its Admins manage roles with <c>PUT users/{id}/roles</c>. Inactive Admins keep
    /// their role.
    /// </summary>
    /// <remarks>
    /// An existing account is appointed immediately. An unknown e-mail given with a name gets an account without a
    /// password, and is e-mailed a link for setting one, valid for one hour; after that the person can request a new
    /// link with <c>POST users/forgot-password</c>. The response does not tell whether the e-mail was delivered: call
    /// again with the same e-mail to resend the invitation. An Admin who has never set a password is replaced by the
    /// appointment of someone else, losing the Admin role and making the invitation link stop working.
    /// </remarks>
    /// <param name="organizationId">The organization id</param>
    /// <param name="request">The account's e-mail or user id (exactly one), and the name when inviting</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">The account is now Admin in the organization; an invitation was sent if it has no password</response>
    /// <response code="400">Neither or both of e-mail and user id given, or the e-mail or name is invalid</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    /// <response code="404">Organization not found, or no account and no name to invite with</response>
    /// <response code="409">The organization already has an active Admin, or the user is inactive</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [HttpPost("organizations/{organizationId:guid}/admins")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AppointFirstAdmin(Guid organizationId, [FromBody] AppointFirstAdminRequest request, CancellationToken cancellationToken)
    {
        await mediator.Send(new AppointFirstAdmin(organizationId, request.Email, request.UserId, request.Name), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Reactivate an inactive Admin of an organization that has no active Admin. Platform admin only. No membership is
    /// added. The inactive flag belongs to the account, so this also restores the user's access in any other
    /// organization they are a member of. An invited Admin who has not set a password yet does not count as active:
    /// they lose the Admin role, and links already e-mailed to them stop working.
    /// </summary>
    /// <param name="organizationId">The organization id</param>
    /// <param name="userId">The id of an existing Admin of the organization</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">The Admin's account is active again</response>
    /// <response code="400">The account could not be updated</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    /// <response code="404">Organization not found, or the user is not an Admin of it</response>
    /// <response code="409">The organization already has an active Admin who has set a password, or the user's account is already active</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [HttpPut("organizations/{organizationId:guid}/admins/{userId:guid}/activate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ActivateAdmin(Guid organizationId, Guid userId, CancellationToken cancellationToken)
    {
        await mediator.Send(new ActivateOrganizationAdmin(organizationId, userId), cancellationToken);
        return NoContent();
    }

    /// <summary>Get the profile of an organization the caller is a member of.</summary>
    /// <response code="200">The organization</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="404">Organization not found, or the caller is not a member</response>
    [HttpGet("organizations/{organizationId:guid}")]
    [ProducesResponseType<ApiOrganization>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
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
    [ProducesResponseType<ApiOrganization>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiOrganization>> UpdateOrganization(Guid organizationId, [FromBody] UpdateOrganizationRequest request)
    {
        if (await AuthorizeAdminAsync(organizationId) is { } denied)
            return denied;

        return new ApiOrganization(await mediator.Send(new UpdateOrganization(organizationId, request)));
    }

    /// <summary>
    /// Permanently delete an empty organization, including its logo and other stored files. Platform admin only.
    /// The organization must have no bands, sets, parts, categories or members; there is no force option.
    /// </summary>
    /// <response code="204">The organization was deleted</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    /// <response code="404">Organization not found</response>
    /// <response code="409">The organization is not empty; the problem detail lists what is still there</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [HttpDelete("organizations/{organizationId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteOrganization(Guid organizationId, CancellationToken cancellationToken)
    {
        await mediator.Send(new DeleteOrganization(organizationId), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Deactivate an organization. Platform admin only. Its members lose access and its public profile is hidden;
    /// data, memberships and user accounts are kept.
    /// </summary>
    /// <response code="204">The organization is inactive (also when it already was)</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    /// <response code="404">Organization not found</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [HttpPut("organizations/{organizationId:guid}/deactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeactivateOrganization(Guid organizationId, CancellationToken cancellationToken)
    {
        await mediator.Send(new SetOrganizationInactive(organizationId, Inactive: true), cancellationToken);
        return NoContent();
    }

    /// <summary>Reactivate a deactivated organization, restoring its members' access. Platform admin only.</summary>
    /// <response code="204">The organization is active (also when it already was)</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    /// <response code="404">Organization not found</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [HttpPut("organizations/{organizationId:guid}/activate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ActivateOrganization(Guid organizationId, CancellationToken cancellationToken)
    {
        await mediator.Send(new SetOrganizationInactive(organizationId, Inactive: false), cancellationToken);
        return NoContent();
    }

    /// <summary>Upload or replace an organization's logo (PNG, JPEG or WebP, at most 1 MB). Requires Admin in the organization.</summary>
    /// <response code="200">The organization with its new logo URL</response>
    /// <response code="400">The file is missing, empty, too large or not a supported image</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is a member but not Admin in the organization</response>
    /// <response code="404">Organization not found, or the caller is not a member</response>
    /// <response code="424">The logo could not be stored in blob storage</response>
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(OrganizationLogoFormat.MaxFileSize + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = OrganizationLogoFormat.MaxFileSize + 64 * 1024)]
    [RequiredFormFields("File")]
    [HttpPut("organizations/{organizationId:guid}/logo")]
    [ProducesResponseType<ApiOrganization>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status424FailedDependency)]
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
    /// <response code="424">The logo could not be read from blob storage</response>
    [HttpGet("organizations/{organizationId:guid}/logo")]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(void), StatusCodes.Status304NotModified)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status424FailedDependency)]
    [ProducesFile(OrganizationLogoFormat.Png, OrganizationLogoFormat.Jpeg, OrganizationLogoFormat.WebP)]
    public async Task<IActionResult> GetLogo(Guid organizationId, CancellationToken cancellationToken)
    {
        if (await AuthorizeAsync(organizationId, TenantRoleRequirement.Member) is { } denied)
            return denied;

        var logo = await mediator.Send(new GetOrganizationLogo(organizationId), cancellationToken);
        return await LogoResultAsync(logo, "private, max-age=31536000, immutable");
    }

    /// <summary>
    /// Public profile of an active organization by exact slug, for the login page. Anonymous and rate limited per
    /// client IP. Returns only name, short name, slug and logo URL.
    /// </summary>
    /// <response code="200">The public profile</response>
    /// <response code="404">No active organization with this slug (unknown and inactive slugs are indistinguishable)</response>
    /// <response code="429">Too many requests from this client</response>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PublicOrganization)]
    [HttpGet("organizations/by-slug/{slug}")]
    [ProducesResponseType<ApiPublicOrganization>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiPublicOrganization>> GetPublicOrganization(string slug, CancellationToken cancellationToken) =>
        new ApiPublicOrganization(await mediator.Send(new GetPublicOrganizationProfile(slug), cancellationToken));

    /// <summary>Logo of an active organization by exact slug. Anonymous and rate limited per client IP.</summary>
    /// <param name="slug">The organization's slug</param>
    /// <param name="v">Logo version from <c>logoUrl</c>; when it matches the current logo the response is cacheable indefinitely</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The logo image</response>
    /// <response code="304">The cached logo is current</response>
    /// <response code="404">No active organization with this slug, or it has no logo</response>
    /// <response code="424">The logo could not be read from blob storage</response>
    /// <response code="429">Too many requests from this client</response>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.PublicOrganization)]
    [HttpGet("organizations/by-slug/{slug}/logo")]
    [ProducesResponseType<Stream>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(void), StatusCodes.Status304NotModified)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status424FailedDependency)]
    [ProducesFile(OrganizationLogoFormat.Png, OrganizationLogoFormat.Jpeg, OrganizationLogoFormat.WebP)]
    public async Task<IActionResult> GetPublicLogo(string slug, [FromQuery] string? v, CancellationToken cancellationToken)
    {
        var logo = await mediator.Send(new GetPublicOrganizationLogo(slug), cancellationToken);
        return await LogoResultAsync(logo, v == logo.Version ? "public, max-age=31536000, immutable" : "public, no-cache");
    }

    private async Task<IActionResult> LogoResultAsync(GetOrganizationLogo.Result logo, string cacheControl)
    {
        var entityTag = new EntityTagHeaderValue($"\"{logo.Version}\"");
        if (Request.GetTypedHeaders().IfNoneMatch?.Any(tag => tag.Compare(entityTag, useStrongComparison: true)) == true)
        {
            await logo.Content.DisposeAsync();
            return StatusCode((int)HttpStatusCode.NotModified);
        }

        Response.GetTypedHeaders().ETag = entityTag;
        Response.Headers.CacheControl = cacheControl;
        return File(logo.Content, logo.ContentType);
    }

    /// <summary>Remove an organization's logo. Requires Admin in the organization.</summary>
    /// <response code="204">The logo was removed</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is a member but not Admin in the organization</response>
    /// <response code="404">Organization or logo not found, or the caller is not a member</response>
    [HttpDelete("organizations/{organizationId:guid}/logo")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(void), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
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
