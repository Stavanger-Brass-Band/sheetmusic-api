using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using System.Linq;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Where a global Identity role lives once it is tied to a tenant: band roles go to the SBB band,
/// organization roles to Stavanger Brass Band with <c>BandId = null</c>.
/// </summary>
public sealed record RoleMembershipScope(string Role, Guid OrganizationId, Guid? BandId);

/// <summary>
/// Maps the global Identity roles in <see cref="Roles"/> to <see cref="Membership"/> rows, so the role endpoints
/// can write to both <c>AspNetUserRoles</c> and <c>Memberships</c> until the role endpoints become tenant-aware (#507).
/// Mirrors the mapping used by the <c>CopyUserRolesToMemberships</c> migration (#493); keep the two in sync.
/// </summary>
public static class RoleMembershipMapping
{
    private static readonly Dictionary<string, RoleMembershipScope> Scopes = new(StringComparer.OrdinalIgnoreCase)
    {
        [Roles.Musikant] = new(Roles.Musikant, TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId),
        [Roles.Prosjektleder] = new(Roles.Prosjektleder, TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId),
        [Roles.Arkivleser] = new(Roles.Arkivleser, TenantSeed.StavangerBrassBandOrganizationId, null),
        [Roles.Noteansvarlig] = new(Roles.Noteansvarlig, TenantSeed.StavangerBrassBandOrganizationId, null),
        [Roles.Admin] = new(Roles.Admin, TenantSeed.StavangerBrassBandOrganizationId, null),
    };

    /// <summary>The organizations any mapped role lands in.</summary>
    public static readonly IReadOnlyList<Guid> OrganizationIds = [.. Scopes.Values.Select(scope => scope.OrganizationId).Distinct()];

    public static bool TryGetScope(string roleName, [NotNullWhen(true)] out RoleMembershipScope? scope) =>
        Scopes.TryGetValue(roleName, out scope);

    /// <summary>The mapped roles that land in one of <paramref name="organizationIds"/>.</summary>
    public static IReadOnlyList<string> RoleNamesIn(IEnumerable<Guid> organizationIds)
    {
        var organizations = organizationIds.ToHashSet();
        return [.. Scopes.Values.Where(scope => organizations.Contains(scope.OrganizationId)).Select(scope => scope.Role)];
    }

    /// <summary>
    /// Throws for a role with no mapping, so a new role can never be silently left out of <c>Memberships</c>.
    /// </summary>
    public static RoleMembershipScope GetScope(string roleName) =>
        TryGetScope(roleName, out var scope)
            ? scope
            : throw new InvalidOperationException($"Role '{roleName}' has no Membership mapping. Add it to {nameof(RoleMembershipMapping)}.");

    public static Membership CreateMembership(Guid userId, RoleMembershipScope scope) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        OrganizationId = scope.OrganizationId,
        BandId = scope.BandId,
        Role = scope.Role
    };

    public static IQueryable<Membership> WhereMatches(this IQueryable<Membership> memberships, Guid userId, RoleMembershipScope scope) =>
        memberships.Where(m => m.UserId == userId
            && m.OrganizationId == scope.OrganizationId
            && m.BandId == scope.BandId
            && m.Role == scope.Role);

    /// <summary>
    /// Call before writing a membership to an existing account. A user without any membership gets its roles from
    /// <c>AspNetUserRoles</c> (read fallback until #515), which the first row would silently revoke, including a
    /// last Admin (#602). Saves the derived memberships so the user keeps them. Call inside the serializable
    /// transaction that writes the new membership, or a concurrent role removal can be undone.
    /// </summary>
    public static async Task MaterializeLegacyMembershipsAsync(this SheetMusicContext db, Guid userId, CancellationToken cancellationToken = default)
    {
        if (await db.Memberships.AnyAsync(m => m.UserId == userId, cancellationToken))
            return;

        var roleNames = await db.Roles
            .Where(role => db.UserRoles.Any(userRole => userRole.UserId == userId && userRole.RoleId == role.Id))
            .Select(role => role.Name!)
            .ToListAsync(cancellationToken);

        foreach (var roleName in roleNames)
        {
            if (TryGetScope(roleName, out var scope))
                db.Memberships.Add(CreateMembership(userId, scope));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Whether <paramref name="userId"/> (active or not) belongs to <paramref name="organizationId"/>: holds a
    /// membership there, or - read fallback until #515 - has no memberships at all but legacy <c>AspNetUserRoles</c>
    /// rows, which map to the organizations in <see cref="OrganizationIds"/>.
    /// </summary>
    public static async Task<bool> IsMemberOfOrganizationAsync(this SheetMusicContext db, Guid userId, Guid organizationId, CancellationToken cancellationToken = default)
    {
        if (await db.Memberships.AnyAsync(m => m.UserId == userId && m.OrganizationId == organizationId, cancellationToken))
            return true;

        return OrganizationIds.Contains(organizationId)
            && !await db.Memberships.AnyAsync(m => m.UserId == userId, cancellationToken)
            && await db.UserRoles.AnyAsync(userRole => userRole.UserId == userId, cancellationToken);
    }
}
