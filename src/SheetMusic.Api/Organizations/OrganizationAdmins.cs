using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Errors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Organizations;

/// <summary>
/// Who counts as organization Admin, and the guard keeping an organization from losing its last one (#602).
/// </summary>
internal static class OrganizationAdmins
{
    /// <summary>The accounts, active or not, that are organization-wide Admin of the organization.</summary>
    public static IQueryable<ApplicationUser> AdminsOf(this SheetMusicContext db, Guid organizationId)
    {
        // Until #515, an Identity Admin without any membership is Admin of the mapped organization (AuthResolver).
        var includeIdentityAdmins = RoleMembershipMapping.OrganizationIds.Contains(organizationId);

        return db.Users.Where(user => db.Memberships.Any(m => m.UserId == user.Id
                && m.OrganizationId == organizationId
                && m.BandId == null
                && m.Role == Roles.Admin)
            || (includeIdentityAdmins
                && db.UserRoles.Any(userRole => userRole.UserId == user.Id
                    && db.Roles.Any(role => role.Id == userRole.RoleId && role.Name == Roles.Admin))
                && !db.Memberships.Any(m => m.UserId == user.Id)));
    }

    /// <summary>Whether the account is active and, as stored now, organization-wide Admin of the organization.</summary>
    public static Task<bool> IsActiveAdminAsync(this SheetMusicContext db, Guid userId, Guid organizationId, CancellationToken cancellationToken) =>
        db.AdminsOf(organizationId).AnyAsync(u => u.Id == userId && !u.Inactive, cancellationToken);

    /// <summary>
    /// Roles in <see cref="ITenantContext"/> are those held when the request started, so the caller may have lost
    /// Admin since (#662). Call inside the serializable transaction that writes, before changing anything; the read
    /// then keeps the caller's standing from being revoked until the write commits.
    /// </summary>
    public static async Task EnsureCallerStillAdminAsync(this SheetMusicContext db, Guid? callerId, Guid organizationId, CancellationToken cancellationToken)
    {
        if (callerId is not { } id || !await db.IsActiveAdminAsync(id, organizationId, cancellationToken))
            throw new CallerNotAdminError();
    }

    /// <summary>
    /// Takes the Admin role in the organization from those of <paramref name="admins"/>, other than
    /// <paramref name="keepUserId"/>, who never set a password, and stops the links already e-mailed to them from
    /// working (#600). Call inside the serializable transaction that gives the organization its Admin.
    /// </summary>
    /// <returns>The ids of the removed Admins.</returns>
    public static async Task<IReadOnlyList<Guid>> RemoveNeverActivatedAdminsAsync(this SheetMusicContext db,
        UserManager<ApplicationUser> userManager, IEnumerable<ApplicationUser> admins, Guid keepUserId, Guid organizationId,
        CancellationToken cancellationToken)
    {
        var removed = admins.Where(a => a.NeverActivated && a.Id != keepUserId).ToList();
        var userIds = removed.Select(a => a.Id).ToList();
        db.Memberships.RemoveRange(await db.Memberships
            .Where(m => userIds.Contains(m.UserId) && m.OrganizationId == organizationId && m.Role == Roles.Admin)
            .ToListAsync(cancellationToken));

        foreach (var user in removed)
        {
            var result = await userManager.UpdateSecurityStampAsync(user);
            if (!result.Succeeded)
                throw new IdentityOperationError(result.Errors.Select(e => e.Description));
        }

        return userIds;
    }

    /// <summary>
    /// Throws <see cref="LastOrganizationAdminError"/> if <paramref name="userId"/> is the only Admin of the
    /// organization and it still holds bands, sets, parts, categories or other members. An organization holding
    /// nothing may lose its Admin, so that it can be deleted. Inactive Admins count. Call inside the serializable
    /// transaction that removes the Admin, before changing anything.
    /// </summary>
    public static async Task EnsureNotLastAdminAsync(this SheetMusicContext db, Guid userId, Guid organizationId, CancellationToken cancellationToken)
    {
        var admins = db.AdminsOf(organizationId);
        if (!await admins.AnyAsync(u => u.Id == userId, cancellationToken)
            || await admins.AnyAsync(u => u.Id != userId, cancellationToken))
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
