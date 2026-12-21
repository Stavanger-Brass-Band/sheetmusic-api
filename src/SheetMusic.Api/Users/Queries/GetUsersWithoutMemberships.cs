using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Queries;

/// <summary>
/// Users that belong to no organization (#580): no Membership rows and no Identity role that maps to an organization.
/// </summary>
public class GetUsersWithoutMemberships : IRequest<IReadOnlyList<ApplicationUser>>
{
    public class Handler(SheetMusicContext db) : IRequestHandler<GetUsersWithoutMemberships, IReadOnlyList<ApplicationUser>>
    {
        public async Task<IReadOnlyList<ApplicationUser>> Handle(GetUsersWithoutMemberships request, CancellationToken cancellationToken)
        {
            var mappedRoleNames = RoleMembershipMapping.RoleNamesIn(RoleMembershipMapping.OrganizationIds).ToList();

            return await db.Users
                .Where(user => !db.Memberships.Any(m => m.UserId == user.Id)
                    && !db.UserRoles.Any(userRole => userRole.UserId == user.Id
                        && db.Roles.Any(role => role.Id == userRole.RoleId && mappedRoleNames.Contains(role.Name!))))
                .OrderBy(user => user.Email)
                .ToListAsync(cancellationToken);
        }
    }
}
