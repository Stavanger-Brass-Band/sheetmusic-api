using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Organizations.Errors;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Who counts as organization Admin, and the guard keeping an organization from losing its last one (#602).
/// </summary>
public static class OrganizationAdmins
{
    /// <summary>
    /// The Admins of an organization, inactive ones included: organization-wide Admin memberships and, as in
    /// <see cref="AuthResolver"/> until #515, Identity Admins without any membership in the mapped organization.
    /// </summary>
    public static IQueryable<Guid> OrganizationAdminIds(this SheetMusicContext db, Guid organizationId)
    {
        var admins = db.Memberships
            .Where(m => m.OrganizationId == organizationId && m.BandId == null && m.Role == Roles.Admin)
            .Select(m => m.UserId);

        if (!RoleMembershipMapping.OrganizationIds.Contains(organizationId))
            return admins;

        return admins.Concat(db.UserRoles
            .Where(userRole => db.Roles.Any(role => role.Id == userRole.RoleId && role.Name == Roles.Admin)
                && !db.Memberships.Any(m => m.UserId == userRole.UserId))
            .Select(userRole => userRole.UserId));
    }

    /// <summary>
    /// Throws <see cref="LastOrganizationAdminError"/> if <paramref name="userId"/> is the only Admin of the
    /// organization and it still holds bands, sets, parts, categories or other members. An organization holding
    /// nothing may lose its Admin, so that it can be deleted. Call inside the serializable transaction that removes
    /// the Admin, before changing anything.
    /// </summary>
    public static async Task EnsureNotLastAdminAsync(this SheetMusicContext db, Guid userId, Guid organizationId, CancellationToken cancellationToken)
    {
        var adminIds = db.OrganizationAdminIds(organizationId);
        if (!await adminIds.AnyAsync(id => id == userId, cancellationToken)
            || await adminIds.AnyAsync(id => id != userId, cancellationToken))
            return;

        // The caller's tenant filters must not make the archive look empty.
        if (await db.Bands.AnyAsync(b => b.OrganizationId == organizationId, cancellationToken)
            || await db.SheetMusicSets.IgnoreQueryFilters().AnyAsync(s => s.OrganizationId == organizationId, cancellationToken)
            || await db.MusicParts.IgnoreQueryFilters().AnyAsync(p => p.OrganizationId == organizationId, cancellationToken)
            || await db.Categories.IgnoreQueryFilters().AnyAsync(c => c.OrganizationId == organizationId, cancellationToken)
            || await HasOtherMembersAsync(db, userId, organizationId, cancellationToken))
            throw new LastOrganizationAdminError();
    }

    private static async Task<bool> HasOtherMembersAsync(SheetMusicContext db, Guid userId, Guid organizationId, CancellationToken cancellationToken)
    {
        if (await db.Memberships.AnyAsync(m => m.OrganizationId == organizationId && m.UserId != userId, cancellationToken))
            return true;

        var mappedRoles = RoleMembershipMapping.RoleNamesIn([organizationId]);
        return mappedRoles.Count > 0
            && await db.UserRoles.AnyAsync(userRole => userRole.UserId != userId
                && db.Roles.Any(role => role.Id == userRole.RoleId && mappedRoles.Contains(role.Name!))
                && !db.Memberships.Any(m => m.UserId == userRole.UserId), cancellationToken);
    }
}
