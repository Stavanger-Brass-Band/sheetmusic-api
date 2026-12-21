using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Resolves the <see cref="ApplicationUser"/> behind a JWT "sub"/Name claim, together with its roles and
/// tenant memberships, and fills the request's <see cref="TenantContext"/>.
///
/// Roles and memberships are resolved per request rather than minted into the token, so a change takes effect
/// immediately without re-issuing a token. User, roles, memberships and the bands of the user's organizations
/// are loaded in a single database query.
/// </summary>
public class AuthResolver(SheetMusicContext db, TenantContext tenantContext, ILogger<AuthResolver> logger)
{
    /// <summary>
    /// Resolves the <see cref="ApplicationUser"/> matching <paramref name="claimUserId"/>, its current roles and
    /// memberships, or <c>null</c> if no such user exists. For an active user the request's
    /// <see cref="TenantContext"/> is filled; otherwise it stays empty.
    /// </summary>
    public async Task<ResolvedIdentity?> ResolveAsync(Guid claimUserId)
    {
        var resolved = await LoadAsync(claimUserId);
        if (resolved is null)
            return null;

        if (!resolved.Identity.IsInactive)
            tenantContext.Initialize(resolved.Identity.User.Id, resolved.Identity.Memberships, resolved.BandOrganizationIds);

        return resolved.Identity;
    }

    /// <summary>
    /// Gets the reachable memberships of the active user <paramref name="userId"/> without touching the request's
    /// <see cref="TenantContext"/>; empty for an unknown or inactive user. For callers that act on behalf of a user
    /// other than the authenticated one, e.g. a download token holder.
    /// </summary>
    public async Task<IReadOnlyList<TenantMembership>> GetMembershipsAsync(Guid userId)
    {
        var resolved = await LoadAsync(userId);
        return resolved is null || resolved.Identity.IsInactive ? [] : resolved.Identity.Memberships;
    }

    private sealed record LoadedIdentity(ResolvedIdentity Identity, IReadOnlyDictionary<Guid, Guid> BandOrganizationIds);

    private async Task<LoadedIdentity?> LoadAsync(Guid claimUserId)
    {
        var fallbackOrganizationIds = RoleMembershipMapping.OrganizationIds;

        // No query splitting is configured, so EF loads the user and all three collections in one SQL statement.
        var loaded = await db.Users
            .Where(user => user.Id == claimUserId)
            .Select(user => new
            {
                User = user,
                Roles = db.Roles
                    .Where(role => role.Name != null && db.UserRoles.Any(userRole => userRole.UserId == user.Id && userRole.RoleId == role.Id))
                    .Select(role => new { Name = role.Name! })
                    .ToList(),
                Memberships = db.Memberships
                    .Where(membership => membership.UserId == user.Id)
                    .Select(membership => new { membership.OrganizationId, membership.BandId, membership.Role })
                    .ToList(),
                // Active organizations among the user's organizations (or, without any membership, the fallback's
                // mapped organizations). Memberships in inactive organizations are not reachable.
                ActiveOrganizationIds = db.Organizations
                    .Where(organization => !organization.Inactive
                        && (db.Memberships.Any(membership => membership.UserId == user.Id && membership.OrganizationId == organization.Id)
                            || (fallbackOrganizationIds.Contains(organization.Id) && !db.Memberships.Any(membership => membership.UserId == user.Id))))
                    .Select(organization => new { organization.Id })
                    .ToList(),
                // Active bands of those organizations, so organization-wide roles can reach them. An inactive band,
                // or any band of an inactive organization, is not reachable.
                Bands = db.Bands
                    .Where(band => !band.Inactive && !band.Organization.Inactive)
                    .Where(band => db.Memberships.Any(membership => membership.UserId == user.Id && membership.OrganizationId == band.OrganizationId)
                        || (fallbackOrganizationIds.Contains(band.OrganizationId) && !db.Memberships.Any(membership => membership.UserId == user.Id)))
                    .Select(band => new { band.Id, band.OrganizationId })
                    .ToList()
            })
            .FirstOrDefaultAsync();

        if (loaded is null)
            return null;

        IReadOnlyList<string> roles = [.. loaded.Roles.Select(role => role.Name)];

        // The fallback only applies when the user has no Membership rows at all. A user with some rows gets no
        // derived memberships for roles missing from Memberships (fails safe; see #515).
        IReadOnlyList<TenantMembership> allMemberships = loaded.Memberships.Count > 0
            ? [.. loaded.Memberships.Select(m => new TenantMembership(m.OrganizationId, m.BandId, m.Role))]
            : DeriveMembershipsFromRoles(loaded.User.Id, roles);

        var activeOrganizationIds = loaded.ActiveOrganizationIds.Select(organization => organization.Id).ToHashSet();
        var activeBandOrganizationIds = loaded.Bands.ToDictionary(band => band.Id, band => band.OrganizationId);
        IReadOnlyList<TenantMembership> memberships =
        [
            .. allMemberships.Where(m => activeOrganizationIds.Contains(m.OrganizationId)
                && (m.BandId is null || activeBandOrganizationIds.ContainsKey(m.BandId.Value)))
        ];

        return new LoadedIdentity(new ResolvedIdentity(loaded.User, EffectiveRoles(roles, loaded.Memberships.Count > 0 ? memberships : null), memberships), activeBandOrganizationIds);
    }

    /// <summary>
    /// The role names of a user: its <paramref name="memberships"/>' roles once it has Membership rows (#560), plus
    /// the platform admin Identity role, which never has a membership. <paramref name="memberships"/> is <c>null</c>
    /// for a user with no Membership rows, who keeps its <paramref name="identityRoles"/> until #515.
    /// </summary>
    public static IReadOnlyList<string> EffectiveRoles(IReadOnlyList<string> identityRoles, IEnumerable<TenantMembership>? memberships)
    {
        if (memberships is null)
            return identityRoles;

        return [.. memberships.Select(m => m.Role)
            .Concat(identityRoles.Where(role => string.Equals(role, Roles.PlatformAdmin, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Fallback until #515: a user whose <c>AspNetUserRoles</c> were never copied into <c>Memberships</c> gets
    /// memberships derived with the #493 <see cref="RoleMembershipMapping"/>.
    /// </summary>
    private List<TenantMembership> DeriveMembershipsFromRoles(Guid userId, IReadOnlyList<string> roles)
    {
        // Platform admin is a global role that never maps to a tenant (#505).
        roles = [.. roles.Where(role => !string.Equals(role, Roles.PlatformAdmin, StringComparison.OrdinalIgnoreCase))];
        if (roles.Count == 0)
            return [];

        var memberships = new List<TenantMembership>();
        foreach (var role in roles)
        {
            if (RoleMembershipMapping.TryGetScope(role, out var scope))
                memberships.Add(new TenantMembership(scope.OrganizationId, scope.BandId, scope.Role));
            else
                logger.LogWarning("User {UserId} has role {Role} with no Membership mapping; it reaches no tenant.", userId, role);
        }

        logger.LogWarning(
            "User {UserId} has roles {Roles} but no Membership rows; derived memberships from AspNetUserRoles. Backfill Memberships (#493) before #515 removes this fallback.",
            userId, roles);

        return memberships;
    }
}

/// <summary>An <see cref="ApplicationUser"/> together with its currently assigned role names and tenant memberships.</summary>
public record ResolvedIdentity(ApplicationUser User, IReadOnlyList<string> Roles, IReadOnlyList<TenantMembership> Memberships)
{
    /// <summary>Whether the resolved user is currently inactive and should be denied access.</summary>
    public bool IsInactive => User.Inactive;
}
