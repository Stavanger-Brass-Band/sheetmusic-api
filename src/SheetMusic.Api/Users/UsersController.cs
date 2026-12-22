using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Microsoft.Extensions.Options;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.Queries;
using SheetMusic.Api.Users.RequestModels;
using SheetMusic.Api.Users.Services;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users;

/// <summary>
/// User management endpoints using ASP.NET Core Identity.
/// </summary>
[ApiVersion("2.0")]
[Authorize]
[ApiController]
[Produces("application/json")]
public class UsersController(UserManager<ApplicationUser> userManager, IMediator mediator, IOptions<IdentityOptions> identityOptions, SheetMusicContext db, IAuthorizationService authorizationService, UserAdministrationAccess access, ActiveBandScope bandScope) : ControllerBase
{
    /// <summary>
    /// Authenticate using Identity and receive a JWT access token and refresh token. Supports two
    /// grant types via <paramref name="request"/>.grant_type: "basic" (username/password) issues a new
    /// token pair; "refresh_token" exchanges a still-active refresh token for a new, rotated pair.
    /// </summary>
    /// <param name="request">The grant type, plus either username/password or a refresh_token</param>
    /// <response code="200">The access token and refresh token</response>
    /// <response code="400">Username or password is incorrect, or the refresh token is invalid/expired</response>
    /// <response code="429">Too many requests from this client</response>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Token)]
    [ProducesResponseType(typeof(ApiAccessTokens), (int)HttpStatusCode.OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [HttpPost("token")]
    public async Task<IActionResult> AuthenticateAsync([FromForm] LoginRequest request)
    {
        if (request.grant_type == "refresh_token")
        {
            var refreshed = await mediator.Send(new RefreshAccessToken(request.refresh_token!));
            return Ok(refreshed);
        }

        var tokens = await mediator.Send(new Login(request.username, request.password));
        return Ok(tokens);
    }

    /// <summary>
    /// Register a new user in a band. The user is created as inactive with a <c>Musikant</c> membership in the band
    /// given by <c>bandId</c>, and must be activated by an admin.
    /// </summary>
    /// <param name="request">Details about the new user, including the band they join</param>
    /// <response code="201">Details about the newly created user</response>
    /// <response code="400">If provided input is invalid: the band is missing, unknown, inactive or not open for self-registration, or the e-mail is
    /// already registered (in any organization). A password that does not meet the requirements
    /// returned by <c>GET users/password-requirements</c> produces a <see cref="PasswordRequirementsNotMetError"/></response>
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiUser), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [HttpPost("users/register")]
    public async Task<IActionResult> RegisterAsync([FromBody] UserRequest request)
    {
        var bandId = request.BandId!.Value;
        var organizationId = await db.Bands
            .Where(band => band.Id == bandId && !band.Inactive && band.AllowSelfRegistration && !band.Organization.Inactive)
            .Select(band => (Guid?)band.OrganizationId)
            .SingleOrDefaultAsync() ?? throw new BandNotAvailableError(bandId);

        var user = new ApplicationUser
        {
            Id = request.Id ?? Guid.NewGuid(),
            UserName = request.Email,
            Email = request.Email,
            DisplayName = request.Name,
            Inactive = true
        };

        // Tracked on the context behind userManager, so CreateAsync saves the user and its initial membership together.
        // An existing e-mail fails with the same DuplicateUserName error whichever organization holds the user, and no
        // membership is added (decision: gillespie-507-existing-email).
        var membership = new Membership { Id = Guid.NewGuid(), UserId = user.Id, OrganizationId = organizationId, BandId = bandId, Role = Roles.Musikant };
        db.Memberships.Add(membership);

        var result = await userManager.CreateAsync(user, request.Password);

        if (!result.Succeeded)
        {
            db.Entry(membership).State = EntityState.Detached;
            throw PasswordRequirementsNotMetError.FromFailedResult(result, ApiPasswordRequirements.FromPasswordOptions(identityOptions.Value.Password));
        }

        return new CreatedResult("users", new ApiUser(user));
    }

    /// <summary>
    /// Update a user's name, email address, or password. Admins can update any user.
    /// </summary>
    /// <param name="identifier">The guid of the user to update</param>
    /// <param name="request">The updated user details</param>
    /// <response code="200">User was updated successfully</response>
    /// <response code="400">Unable to identify the authenticated user, the new email is invalid or already in use,
    /// or the new password does not meet the requirements returned by <c>GET users/password-requirements</c>
    /// (<see cref="PasswordRequirementsNotMetError"/>).</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. Only the user themselves or an Administrator can update the password</response>
    /// <response code="404">User not found</response>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPut("users/{identifier}")]
    public async Task<IActionResult> UpdateUser(Guid identifier, [FromBody] UpdateUserRequest request)
    {
        await mediator.Send(new UpdateUser(identifier, User, request));
        return Ok();
    }

    /// <summary>
    /// Upload or replace a user's profile picture. Users may update their own picture; Administrators may update any user's picture.
    /// </summary>
    /// <param name="identifier">The guid of the user whose profile picture will be changed.</param>
    /// <param name="request">The source image and square crop in post-orientation source image pixels.</param>
    /// <param name="cancellationToken">The cancellation token for the upload operation.</param>
    /// <response code="200">The new profile-picture version.</response>
    /// <response code="400">The file is malformed, unsupported, too large, animated, or has an invalid crop.</response>
    /// <response code="401">Authorization header is invalid or missing.</response>
    /// <response code="403">The caller is neither the user nor an Administrator.</response>
    /// <response code="404">User not found.</response>
    /// <response code="409">Another request changed this profile picture; retry the operation.</response>
    /// <response code="424">Blob storage could not store the picture.</response>
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ProfilePictureProcessor.MaxFileSize)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProfilePictureProcessor.MaxFileSize)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status424FailedDependency)]
    [HttpPut("users/{identifier:guid}/profile-picture")]
    public async Task<ActionResult<ApiProfilePicture>> UploadProfilePictureAsync(Guid identifier, [FromForm] ProfilePictureUploadRequest request, CancellationToken cancellationToken)
    {
        if (request.File is null || request.File.Length == 0)
            throw new InvalidProfilePictureError("A non-empty profile picture file is required");

        await using var content = request.File.OpenReadStream();
        var version = await mediator.Send(new UploadProfilePicture(identifier, User, content, request), cancellationToken);
        return Ok(new ApiProfilePicture(version));
    }

    /// <summary>
    /// Retrieve a user's profile picture. Any authenticated user may retrieve a current profile picture.
    /// </summary>
    /// <param name="identifier">The guid of the user whose profile picture will be returned.</param>
    /// <param name="cancellationToken">The cancellation token for the download operation.</param>
    /// <response code="200">The processed WebP profile picture.</response>
    /// <response code="401">Authorization header is invalid or missing.</response>
    /// <response code="304">The picture matches the <c>If-None-Match</c> entity tag.</response>
    /// <response code="404">User or profile picture not found.</response>
    /// <response code="424">Blob storage could not be read.</response>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status424FailedDependency)]
    [HttpGet("users/{identifier:guid}/profile-picture")]
    public async Task<IActionResult> GetProfilePictureAsync(Guid identifier, CancellationToken cancellationToken)
    {
        if (await access.AuthorizeAsync(User, identifier, UserAccessLevel.SharedOrganization, allowSelf: true, cancellationToken) == UserAccessResult.NotFound)
            throw new NotFoundError($"users/{identifier}", "User not found");

        var picture = await mediator.Send(new GetProfilePicture(identifier), cancellationToken);
        var entityTag = new EntityTagHeaderValue($"\"{picture.Version:N}\"");
        if (Request.GetTypedHeaders().IfNoneMatch?.Any(tag => tag.Compare(entityTag, useStrongComparison: true)) == true)
        {
            await picture.Content.DisposeAsync();
            return StatusCode((int)HttpStatusCode.NotModified);
        }

        Response.GetTypedHeaders().ETag = entityTag;
        Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        return File(picture.Content, "image/webp");
    }

    /// <summary>
    /// Remove a user's profile picture. Users may remove their own picture; Administrators may remove any user's picture.
    /// </summary>
    /// <param name="identifier">The guid of the user whose profile picture will be removed.</param>
    /// <param name="cancellationToken">The cancellation token for the deletion operation.</param>
    /// <response code="204">The profile picture was removed.</response>
    /// <response code="400">The authenticated user could not be identified, or the account could not be updated.</response>
    /// <response code="401">Authorization header is invalid or missing.</response>
    /// <response code="403">The caller is neither the user nor an Administrator.</response>
    /// <response code="404">User or profile picture not found.</response>
    /// <response code="409">Another request changed this profile picture; retry the operation.</response>
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpDelete("users/{identifier:guid}/profile-picture")]
    public async Task<IActionResult> RemoveProfilePictureAsync(Guid identifier, CancellationToken cancellationToken)
    {
        await mediator.Send(new RemoveProfilePicture(identifier, User), cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Get the password complexity requirements enforced when registering, updating a password, or
    /// resetting a password. Backed by the same configured policy used to enforce those rules, so a
    /// client can render a requirements checklist before submission.
    /// </summary>
    /// <response code="200">The configured password requirements</response>
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [HttpGet("users/password-requirements")]
    public async Task<ActionResult<ApiPasswordRequirements>> GetPasswordRequirementsAsync()
    {
        var requirements = await mediator.Send(new GetPasswordRequirements());

        return Ok(requirements);
    }

    /// <summary>
    /// Get the active musician roster with assigned roles, available to authenticated members.
    /// </summary>
    /// <param name="cancellationToken">The token used to cancel the request.</param>
    /// <response code="200">A privacy-reduced list of active musicians with assigned parts and roles</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="404">The X-Band-Id band is malformed, unknown or unreachable</response>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("musicians")]
    public async Task<ActionResult<IReadOnlyList<ApiMusician>>> GetMusiciansAsync(CancellationToken cancellationToken)
    {
        var musicians = await mediator.Send(new GetMusicianCollection(), cancellationToken);
        return Ok(musicians.Select(musician => new ApiMusician(musician.Musician, musician.Roles)).ToList());
    }

    /// <summary>
    /// Get the users in the organizations the caller administers. Admin only. The active band (<c>X-Band-Id</c> header,
    /// or the caller's only band) narrows the list to users with a role in that band or an organization-wide role in
    /// its organization.
    /// </summary>
    /// <response code="200">A list of users; empty when the active band is outside the organizations the caller administers</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User does not have required privileges (Administrator)</response>
    /// <response code="404">The X-Band-Id band is malformed, unknown or unreachable</response>
    [Authorize(AuthPolicy.Admin)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("users")]
    public async Task<IActionResult> GetAll()
    {
        var users = await mediator.Send(new GetUserCollection([.. access.AdminOrganizationIds]));

        return Ok(users.Select(u => new ApiUserDetail(u.User, u.Roles, u.Parts)));
    }

    /// <summary>
    /// Users without any organization membership (#580). Platform admins only; they can then view, activate,
    /// deactivate or delete these users through the regular <c>users/{id}</c> endpoints.
    /// </summary>
    /// <response code="200">Users that belong to no organization</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">The caller is not a platform admin</response>
    [Authorize(Roles = Roles.PlatformAdmin)]
    [ProducesResponseType(typeof(ApiUserDetail[]), (int)HttpStatusCode.OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpGet("users/without-memberships")]
    public async Task<IActionResult> GetUsersWithoutMembershipsAsync(CancellationToken cancellationToken)
    {
        var users = await mediator.Send(new GetUsersWithoutMemberships(), cancellationToken);

        return Ok(users.Select(user => new ApiUserDetail(user, [], [])));
    }

    /// <summary>
    /// Get a user by ID or "me" for the current user. Admins can view any user; other users may only view themselves.
    /// </summary>
    /// <remarks>
    /// <c>roles</c> lists the user's roles as before. <c>memberships</c> lists the roles per organization, and per
    /// band for band roles (<c>band</c> is <c>null</c> for organization-wide roles). Inactive organizations and bands
    /// are omitted. When viewing another user, only memberships in organizations the caller is a member of are returned.
    /// </remarks>
    /// <param name="identifier">The guid of the user, or "me" for the current user</param>
    /// <param name="tenantContext">The caller's resolved organizations and bands</param>
    /// <response code="200">The user details, including assigned roles and memberships</response>
    /// <response code="400">Identifier could not be parsed, or the authenticated user could not be identified</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. Only the user themselves or an Administrator can view this user</response>
    /// <response code="404">User not found</response>
    [ProducesResponseType(typeof(ApiUserDetail), (int)HttpStatusCode.OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("users/{identifier}")]
    public async Task<IActionResult> GetByIdAsync(string identifier, [FromServices] ITenantContext tenantContext)
    {
        if (identifier == "me")
        {
            identifier = HttpContext?.User?.Identity?.Name ?? string.Empty;
        }

        if (!Guid.TryParse(identifier, out var id))
            return BadRequest(new ProblemDetails { Title = "Unable to parse identifier" });

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.Name), out var authenticatedUserId))
            return BadRequest("Unable to find Name claim and identify user");

        if (authenticatedUserId == id)
        {
            var self = await mediator.Send(new GetUser(id));
            return Ok(new ApiUserDetail(self.User, self.Roles, self.Parts, ApiUserMembership.FromMemberships(self.Memberships)));
        }

        if (await AuthorizeTargetUserAsync(id, UserAccessLevel.Administer) is { } denied)
            return denied;

        var result = await mediator.Send(new GetUser(id, access.AdminOrganizationIds.ToHashSet()));

        return Ok(new ApiUserDetail(result.User, result.Roles, result.Parts, ApiUserMembership.FromMemberships(result.Memberships)));
    }

    /// <summary>
    /// Replaces the parts assigned to a user's musician record in a band, creating the record if missing. Admin in the
    /// band's organization only. Parts must belong to the band's organization catalog.
    /// </summary>
    /// <param name="id">The guid of the user to assign parts to</param>
    /// <param name="request">The identifiers of the parts to assign</param>
    /// <param name="bandId">The band; falls back to the active band (<c>X-Band-Id</c> header, or the caller's only band)</param>
    /// <response code="200">Parts were assigned successfully</response>
    /// <response code="400">The supplied part identifiers are invalid, or X-Band-Id is required to pick the band</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User does not have required privileges (Administrator)</response>
    /// <response code="404">The band, user or one or more parts were not found in the band's organization</response>
    [Authorize(AuthPolicy.Admin)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPut("users/{id}/parts")]
    public async Task<IActionResult> AssignPartsAsync(Guid id, [FromBody] AssignPartsToUserRequest request, [FromQuery] Guid? bandId)
    {
        // The musician lives in the requested band (bandId query), else the active band (X-Band-Id, or the caller's
        // only band): the caller must be Admin in that band's organization and the user must be administrable by the caller.
        Guid targetBandId;
        Guid organizationId;
        if (bandId is { } queryBand)
        {
            targetBandId = queryBand;
            var (resolvedOrganizationId, denied) = await AuthorizeRoleScopeAsync(queryBand, null);
            if (denied is not null)
                return denied;
            organizationId = resolvedOrganizationId;
        }
        else
        {
            var band = await bandScope.GetWriteBandAsync(HttpContext.RequestAborted);
            targetBandId = band.BandId!.Value;
            organizationId = band.OrganizationId!.Value;
            if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId), TenantRoleRequirement.Admin, $"bands/{targetBandId}") is { } denied)
                return denied;
        }
        if (await AuthorizeTargetUserAsync(id, UserAccessLevel.Administer) is { } targetDenied)
            return targetDenied;

        await mediator.Send(new AssignPartsToUser(id, targetBandId, organizationId, request.PartIds));
        return Ok();
    }

    /// <summary>
    /// Activate a user, allowing them to log in. Admin only.
    /// </summary>
    /// <param name="id">The guid of the user to activate</param>
    /// <response code="200">User was activated successfully</response>
    /// <response code="400">The identity operation failed</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User does not have required privileges (Administrator)</response>
    /// <response code="404">User not found</response>
    [Authorize(AuthPolicy.ManageUserAccounts)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPut("users/{id}/activate")]
    public async Task<IActionResult> ActivateUserAsync(Guid id)
    {
        if (await AuthorizeTargetUserAsync(id, UserAccessLevel.ManageAccount) is { } denied)
            return denied;

        await mediator.Send(new ActivateUser(id));
        return Ok();
    }

    /// <summary>
    /// Deactivate a user, preventing them from logging in. Admin only.
    /// </summary>
    /// <param name="id">The guid of the user to deactivate</param>
    /// <response code="200">User was deactivated successfully</response>
    /// <response code="400">The identity operation failed</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User does not have required privileges (Administrator)</response>
    /// <response code="404">User not found</response>
    [Authorize(AuthPolicy.ManageUserAccounts)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPut("users/{id}/deactivate")]
    public async Task<IActionResult> DeactivateUserAsync(Guid id)
    {
        if (await AuthorizeTargetUserAsync(id, UserAccessLevel.ManageAccount) is { } denied)
            return denied;

        await mediator.Send(new DeactivateUser(id));
        return Ok();
    }

    /// <summary>
    /// Assign a role to a user at band or organization level. Admin in the target organization only.
    /// </summary>
    /// <param name="id">The guid of the user to assign the role to</param>
    /// <param name="request">The role to assign, with <c>bandId</c> for band roles (Musikant, Prosjektleder) or
    /// <c>organizationId</c> for organization roles (Arkivleser, Noteansvarlig, Admin)</param>
    /// <response code="200">Role was assigned successfully</response>
    /// <response code="400">Unknown role, or the scope doesn't match the role's level</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Admin in the target organization</response>
    /// <response code="404">The band, organization or user is not in the caller's organizations</response>
    [Authorize(AuthPolicy.Admin)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPut("users/{id}/roles")]
    public async Task<IActionResult> AssignRoleAsync(Guid id, [FromBody] AssignRoleRequest request)
    {
        var (organizationId, denied) = await AuthorizeRoleScopeAsync(request.BandId, request.OrganizationId);
        if (denied is not null)
            return denied;

        await mediator.Send(new AssignRole(id, request.RoleName, organizationId, request.BandId));
        return Ok();
    }

    /// <summary>
    /// Remove a role from a user at band or organization level. Admin in the target organization only.
    /// </summary>
    /// <param name="id">The guid of the user to remove the role from</param>
    /// <param name="roleName">The name of the role to remove</param>
    /// <param name="bandId">The band, for band roles (Musikant, Prosjektleder)</param>
    /// <param name="organizationId">The organization, for organization roles (Arkivleser, Noteansvarlig, Admin)</param>
    /// <response code="204">Role was removed successfully (or the user didn't hold it)</response>
    /// <response code="400">Unknown role, or the scope doesn't match the role's level</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Admin in the target organization</response>
    /// <response code="404">The band, organization or user is not in the caller's organizations</response>
    /// <response code="409">The user is the only Admin of an organization that still has bands, sets, parts,
    /// categories or other members</response>
    [Authorize(AuthPolicy.Admin)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpDelete("users/{id}/roles/{roleName}")]
    public async Task<IActionResult> RemoveRoleAsync(Guid id, string roleName, [FromQuery] Guid? bandId, [FromQuery] Guid? organizationId)
    {
        if (!RoleScope.IsValid(roleName, bandId, organizationId))
            throw new InvalidQueryParametersError(Roles.All.Contains(roleName, StringComparer.OrdinalIgnoreCase)
                ? RoleScope.Describe(roleName)
                : $"Role name must be one of: {string.Join(", ", Roles.All)}.");

        var (targetOrganizationId, denied) = await AuthorizeRoleScopeAsync(bandId, organizationId);
        if (denied is not null)
            return denied;

        await mediator.Send(new RemoveRole(id, roleName, targetOrganizationId, bandId));
        return NoContent();
    }

    /// <summary>
    /// Add an existing account, by e-mail or user id (#581), as <c>Musikant</c> in a band of the caller's organization (#562), e.g. a
    /// member of another organization. Admin in the band's organization only. Idempotent: an existing membership
    /// returns 204 as well. Only the new membership is written; the response carries no data about the account or its
    /// other memberships. An unknown user id also returns 204 and changes nothing, so ids cannot be probed (#517).
    /// </summary>
    /// <param name="request">The account's e-mail or user id (exactly one) and the band it joins</param>
    /// <response code="204">The account is a member of the band, or no account has the given user id</response>
    /// <response code="400">Neither or both of e-mail and user id given, or the e-mail or band is invalid</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Admin in the band's organization</response>
    /// <response code="404">The band is not in the caller's organizations, or no account has that e-mail</response>
    [Authorize(AuthPolicy.Admin)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpPost("users/memberships")]
    public async Task<IActionResult> AddMemberAsync([FromBody] AddMemberRequest request)
    {
        var (organizationId, denied) = await AuthorizeRoleScopeAsync(request.BandId, null);
        if (denied is not null)
            return denied;

        await mediator.Send(new AddMember(request.Email, request.UserId, organizationId, request.BandId!.Value));
        return NoContent();
    }

    /// <summary>
    /// Delete a user. Defaults to a soft delete (deactivation). Pass <paramref name="hardDelete"/>=true to permanently remove the user. Admin only.
    /// </summary>
    /// <param name="id">The guid of the user to delete</param>
    /// <param name="hardDelete">If true, permanently removes the user instead of deactivating it</param>
    /// <response code="204">User was deleted successfully</response>
    /// <response code="400">The identity operation failed</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User does not have required privileges (Administrator)</response>
    /// <response code="404">User not found</response>
    /// <response code="409">Hard delete only: the user is the only Admin of an organization that still has bands,
    /// sets, parts, categories or other members. Nothing is changed</response>
    [Authorize(AuthPolicy.ManageUserAccounts)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpDelete("users/{id}")]
    public async Task<IActionResult> DeleteUserAsync(Guid id, [FromQuery] bool hardDelete = false)
    {
        if (await AuthorizeTargetUserAsync(id, UserAccessLevel.ManageAccount) is { } denied)
            return denied;

        await mediator.Send(new DeleteUser(id, hardDelete));
        return NoContent();
    }

    /// <summary>
    /// Request a password reset email. Always returns 200 to prevent user enumeration.
    /// Rate limited per client IP to prevent abuse of the outbound email flow.
    /// </summary>
    /// <param name="request">The email address of the user requesting a reset</param>
    /// <response code="200">Request was accepted (regardless of whether the email is registered)</response>
    /// <response code="400">The email address is missing or invalid</response>
    /// <response code="429">Too many requests from this client</response>
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.ForgotPassword)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [HttpPost("users/forgot-password")]
    public async Task<IActionResult> ForgotPasswordAsync([FromBody] ForgotPasswordRequest request)
    {
        await mediator.Send(new RequestPasswordReset(request.Email));
        return Ok();
    }

    /// <summary>
    /// Reset a user's password using a token received via email.
    /// </summary>
    /// <param name="request">The email, reset token and new password</param>
    /// <response code="200">Password was reset successfully</response>
    /// <response code="400">The reset token is invalid or expired</response>
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [HttpPost("users/reset-password")]
    public async Task<IActionResult> ResetPasswordAsync([FromBody] ResetPasswordRequest request)
    {
        await mediator.Send(new ResetPassword(request.Email, request.Token, request.NewPassword));
        return Ok();
    }

    // Resource-based check against the target user's memberships (#517): 404 outside the caller's organizations,
    // 403 inside them without the required Admin role(s).
    private async Task<ActionResult?> AuthorizeTargetUserAsync(Guid id, UserAccessLevel level) =>
        await access.AuthorizeAsync(User, id, level, allowSelf: false, HttpContext.RequestAborted) switch
        {
            UserAccessResult.NotFound => throw new NotFoundError($"users/{id}", "User not found"),
            UserAccessResult.Forbidden => Forbid(),
            _ => null
        };

    /// <summary>
    /// Resolves the organization a role scope targets (the band's organization, or the organization itself) and checks
    /// that the caller is Admin there. Unknown bands/organizations and those outside the caller's organizations are
    /// 404; Admin missing inside the caller's organization is 403.
    /// </summary>
    private async Task<(Guid OrganizationId, ActionResult? Denied)> AuthorizeRoleScopeAsync(Guid? bandId, Guid? organizationId, string? resourcePathOverride = null)
    {
        Guid targetOrganizationId;
        string resourcePath;
        if (bandId is { } band)
        {
            resourcePath = resourcePathOverride ?? $"bands/{band}";
            targetOrganizationId = await db.Bands.Where(b => b.Id == band).Select(b => (Guid?)b.OrganizationId).SingleOrDefaultAsync()
                ?? throw new NotFoundError(resourcePath);
        }
        else
        {
            targetOrganizationId = organizationId!.Value;
            resourcePath = $"organizations/{targetOrganizationId}";
            if (!await db.Organizations.AnyAsync(o => o.Id == targetOrganizationId))
                throw new NotFoundError(resourcePath);
        }

        var denied = await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(targetOrganizationId), TenantRoleRequirement.Admin, resourcePath);
        return (targetOrganizationId, denied);
    }
}
