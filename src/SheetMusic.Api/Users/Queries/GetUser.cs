using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Queries;

public class GetUser(Guid userId, IReadOnlyCollection<Guid>? roleOrganizationIds = null) : IRequest<GetUser.Result>
{
    public Guid UserId { get; } = userId;

    /// <summary>When set, roles are limited to the user's memberships in these organizations (#517).</summary>
    public IReadOnlyCollection<Guid>? RoleOrganizationIds { get; } = roleOrganizationIds;

    public record Result(ApplicationUser User, IReadOnlyList<string> Roles, IReadOnlyList<MusicPart> Parts);

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db) : IRequestHandler<GetUser, Result>
    {
        public async Task<Result> Handle(GetUser request, CancellationToken cancellationToken)
        {
            var user = await userManager.FindByIdAsync(request.UserId.ToString())
                ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

            IReadOnlyList<string> roles = [.. await userManager.GetRolesAsync(user)];
            if (request.RoleOrganizationIds is { } organizationIds)
            {
                var organizationIdList = organizationIds.ToList();
                // Users without Membership rows are placed by their Identity roles, as in AuthResolver.
                roles = await db.Memberships.AnyAsync(m => m.UserId == request.UserId, cancellationToken)
                    ? await db.Memberships
                        .Where(m => m.UserId == request.UserId && organizationIdList.Contains(m.OrganizationId))
                        .Select(m => m.Role)
                        .Distinct()
                        .ToListAsync(cancellationToken)
                    : [.. roles.Intersect(RoleMembershipMapping.RoleNamesIn(organizationIdList), StringComparer.OrdinalIgnoreCase)];
            }
            var parts = await db.Musicians
                .Where(musician => musician.ApplicationUserId == request.UserId)
                .SelectMany(musician => musician.MusicianMusicParts)
                .Include(musicianPart => musicianPart.MusicPart)
                .ThenInclude(part => part.Aliases)
                .OrderBy(musicianPart => musicianPart.MusicPart.SortOrder)
                .Select(musicianPart => musicianPart.MusicPart)
                .ToListAsync(cancellationToken);

            return new Result(user, roles, parts);
        }
    }
}
