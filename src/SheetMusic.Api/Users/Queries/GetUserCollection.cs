using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Queries;

/// <summary>Users with a membership in <paramref name="organizationIds"/>, with roles limited to those organizations (#517).</summary>
public class GetUserCollection(IReadOnlyCollection<Guid> organizationIds) : IRequest<IReadOnlyList<GetUserCollection.Result>>
{
    public IReadOnlyCollection<Guid> OrganizationIds { get; } = organizationIds;

    public record Result(ApplicationUser User, IReadOnlyList<string> Roles, IReadOnlyList<MusicPart> Parts);

    public class Handler(SheetMusicContext db) : IRequestHandler<GetUserCollection, IReadOnlyList<Result>>
    {
        public async Task<IReadOnlyList<Result>> Handle(GetUserCollection request, CancellationToken cancellationToken)
        {
            var organizationIds = request.OrganizationIds.ToList();
            // Users without Membership rows are placed by their Identity roles, as in AuthResolver.
            var fallbackRoleNames = RoleMembershipMapping.RoleNamesIn(organizationIds).ToList();

            var users = await db.Users
                .Where(user => db.Memberships.Any(m => m.UserId == user.Id && organizationIds.Contains(m.OrganizationId))
                    || (!db.Memberships.Any(m => m.UserId == user.Id)
                        && db.UserRoles.Any(userRole => userRole.UserId == user.Id
                            && db.Roles.Any(role => role.Id == userRole.RoleId && fallbackRoleNames.Contains(role.Name!)))))
                .Select(user => new
                {
                    User = user,
                    HasMemberships = db.Memberships.Any(m => m.UserId == user.Id),
                    MembershipRoles = db.Memberships
                        .Where(m => m.UserId == user.Id && organizationIds.Contains(m.OrganizationId))
                        .Select(m => m.Role)
                        .Distinct()
                        .ToList(),
                    FallbackRoles = db.UserRoles
                        .Where(userRole => userRole.UserId == user.Id)
                        .Join(db.Roles, userRole => userRole.RoleId, role => role.Id, (_, role) => role.Name!)
                        .Where(roleName => fallbackRoleNames.Contains(roleName))
                        .ToList(),
                    Parts = db.Musicians
                        .Where(musician => musician.ApplicationUserId == user.Id)
                        .SelectMany(musician => musician.MusicianMusicParts)
                        .Include(musicianPart => musicianPart.MusicPart)
                        .ThenInclude(part => part.Aliases)
                        .OrderBy(musicianPart => musicianPart.MusicPart.SortOrder)
                        .Select(musicianPart => musicianPart.MusicPart)
                        .ToList()
                })
                .ToListAsync(cancellationToken);

            return [.. users.Select(user => new Result(user.User, user.HasMemberships ? user.MembershipRoles : user.FallbackRoles, user.Parts))];
        }
    }
}
