using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;

namespace SheetMusic.Api.Organizations;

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
}
