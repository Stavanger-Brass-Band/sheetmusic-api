using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Errors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>What the caller wants to do with another user (#517).</summary>
public enum UserAccessLevel
{
    /// <summary>See the user, e.g. their profile picture: the caller shares an organization with the user.</summary>
    SharedOrganization,

    /// <summary>View the user's details: Admin in at least one of the user's organizations.</summary>
    Administer,

    /// <summary>
    /// Change the global account (activate/deactivate, delete, e-mail, password, name, profile picture): Admin in
    /// every one of the user's organizations, so org admins stay inside their own organization.
    /// </summary>
    ManageAccount
}

public enum UserAccessResult
{
    Allowed,
    Forbidden,
    NotFound
}

/// <summary>
/// Resource-based authorization (#500) for user management, using the target user's memberships as the resource.
/// Users are global, so they are not covered by tenant query filters: a user without a membership in one of the
/// caller's admin organizations is reported as not found so users in other organizations cannot be enumerated.
/// </summary>
public sealed class UserAdministrationAccess(SheetMusicContext db, ITenantContext tenant, IAuthorizationService authorizationService)
{
    /// <summary>Organizations in which the caller is organization-wide Admin.</summary>
    public IReadOnlySet<Guid> AdminOrganizationIds => tenant.Memberships
        .Where(m => m.IsOrganizationWide && string.Equals(m.Role, Roles.Admin, StringComparison.OrdinalIgnoreCase))
        .Select(m => m.OrganizationId)
        .ToHashSet();

    /// <summary>
    /// Decides whether <paramref name="caller"/> may act on <paramref name="targetUserId"/> at <paramref name="level"/>.
    /// Acting on oneself is always allowed when <paramref name="allowSelf"/> is set.
    /// </summary>
    public async Task<UserAccessResult> AuthorizeAsync(ClaimsPrincipal caller, Guid targetUserId, UserAccessLevel level, bool allowSelf, CancellationToken cancellationToken = default)
    {
        if (allowSelf && Guid.TryParse(caller.FindFirstValue(ClaimTypes.Name), out var callerId) && callerId == targetUserId)
            return UserAccessResult.Allowed;

        var targetOrganizationIds = await GetOrganizationIdsAsync(targetUserId, cancellationToken);

        // #580: users without any membership are outside every organization; only platform admins may manage them.
        if (targetOrganizationIds.Count == 0 && caller.IsInRole(Roles.PlatformAdmin))
            return UserAccessResult.Allowed;

        var sharedOrganizationIds = targetOrganizationIds.Where(tenant.OrganizationIds.Contains).ToList();
        if (sharedOrganizationIds.Count == 0)
            return UserAccessResult.NotFound;

        if (level == UserAccessLevel.SharedOrganization)
            return UserAccessResult.Allowed;

        var adminOrganizationCount = 0;
        foreach (var organizationId in sharedOrganizationIds)
        {
            var result = await authorizationService.AuthorizeAsync(caller, new OrganizationResource(organizationId), TenantRoleRequirement.Admin);
            if (result.Succeeded)
                adminOrganizationCount++;
        }

        if (adminOrganizationCount == 0)
            return UserAccessResult.Forbidden;

        if (level == UserAccessLevel.ManageAccount && adminOrganizationCount < targetOrganizationIds.Count)
            return UserAccessResult.Forbidden;

        return UserAccessResult.Allowed;
    }

    /// <summary>
    /// The organizations whose audit log gets an event about the target user (#601, decision 6): none when acting on
    /// oneself, otherwise those of the user's organizations that the caller is in.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> GetAccountEventOrganizationIdsAsync(ClaimsPrincipal caller, Guid targetUserId, CancellationToken cancellationToken = default)
    {
        if (Guid.TryParse(caller.FindFirstValue(ClaimTypes.Name), out var callerId) && callerId == targetUserId)
            return [];

        var targetOrganizationIds = await GetOrganizationIdsAsync(targetUserId, cancellationToken);
        return [.. targetOrganizationIds.Where(tenant.OrganizationIds.Contains)];
    }

    /// <summary>The organizations the user has a membership in.</summary>
    private async Task<List<Guid>> GetOrganizationIdsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var organizationIds = await db.Memberships
            .Where(m => m.UserId == userId)
            .Select(m => m.OrganizationId)
            .Distinct()
            .ToListAsync(cancellationToken);

        if (organizationIds.Count > 0)
            return organizationIds;

        // Same fallback as AuthResolver: a user without Membership rows is placed by their Identity roles.
        var roleNames = await db.UserRoles
            .Where(userRole => userRole.UserId == userId)
            .Join(db.Roles, userRole => userRole.RoleId, role => role.Id, (_, role) => role.Name!)
            .ToListAsync(cancellationToken);

        return [.. roleNames
            .Select(roleName => RoleMembershipMapping.TryGetScope(roleName, out var scope) ? scope.OrganizationId : (Guid?)null)
            .OfType<Guid>()
            .Distinct()];
    }

    /// <summary>
    /// Like <see cref="AuthorizeAsync"/> (acting on oneself is not exempt), but throws <see cref="NotFoundError"/>
    /// or the exception from <paramref name="forbidden"/> when access is denied.
    /// </summary>
    public async Task EnsureAllowedAsync(ClaimsPrincipal caller, Guid targetUserId, UserAccessLevel level, Func<Exception> forbidden, CancellationToken cancellationToken = default)
    {
        switch (await AuthorizeAsync(caller, targetUserId, level, allowSelf: false, cancellationToken))
        {
            case UserAccessResult.NotFound:
                throw new NotFoundError($"users/{targetUserId}", "User not found");
            case UserAccessResult.Forbidden:
                throw forbidden();
        }
    }

    /// <summary>
    /// Guards activating, deactivating and deleting an account. Call it inside the serializable transaction that
    /// writes, so the target cannot join another organization between the check and the write (#650).
    /// </summary>
    public Task EnsureAccountActionAllowedAsync(ClaimsPrincipal caller, Guid targetUserId, CancellationToken cancellationToken = default) =>
        EnsureAllowedAsync(caller, targetUserId, UserAccessLevel.ManageAccount, () => new AccountActionForbiddenError(), cancellationToken);

    /// <summary>
    /// Users may change their own picture; otherwise this is an account-level action. Call it again inside the
    /// serializable transaction that writes (#667).
    /// </summary>
    public async Task EnsureProfilePictureChangeAllowedAsync(ClaimsPrincipal caller, Guid targetUserId, CancellationToken cancellationToken = default)
    {
        if (Guid.TryParse(caller.FindFirstValue(ClaimTypes.Name), out var callerId) && callerId == targetUserId)
            return;

        await EnsureAllowedAsync(caller, targetUserId, UserAccessLevel.ManageAccount, () => new ProfilePictureForbiddenError(), cancellationToken);
    }
}
