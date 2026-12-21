using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Queries;

public class GetMusicianCollection : IRequest<IReadOnlyList<GetMusicianCollection.Result>>
{
    public record Result(Musician Musician, IReadOnlyList<string> Roles);

    public class Handler(SheetMusicContext db, ActiveBandScope bandScope) : IRequestHandler<GetMusicianCollection, IReadOnlyList<Result>>
    {
        public async Task<IReadOnlyList<Result>> Handle(GetMusicianCollection request, CancellationToken cancellationToken)
        {
            var bandId = bandScope.GetListScope().BandId;
            var musicians = await db.Musicians
                .AsNoTracking()
                .Include(musician => musician.ApplicationUser)
                .Include(musician => musician.MusicianMusicParts)
                    .ThenInclude(musicianPart => musicianPart.MusicPart)
                .Where(musician => musician.ApplicationUser != null
                    && !musician.ApplicationUser.Inactive
                    && musician.MusicianMusicParts.Any()
                    && (bandId == null || musician.BandId == bandId))
                .ToListAsync(cancellationToken);

            var userIds = musicians.Select(musician => musician.ApplicationUser!.Id).ToList();
            var bandIds = musicians.Select(musician => musician.BandId).Distinct().ToList();
            var organizationByBandId = await db.Bands
                .Where(band => bandIds.Contains(band.Id))
                .ToDictionaryAsync(band => band.Id, band => band.OrganizationId, cancellationToken);
            // Membership is the source of truth (#560); users without Membership rows keep their Identity roles until #515.
            var membershipRoles = await db.Memberships
                .Where(m => userIds.Contains(m.UserId))
                .Select(m => new { m.UserId, Membership = new TenantMembership(m.OrganizationId, m.BandId, m.Role) })
                .ToListAsync(cancellationToken);
            var membershipsByUserId = membershipRoles
                .GroupBy(m => m.UserId)
                .ToDictionary(group => group.Key, group => group.Select(m => m.Membership).ToList());
            var roleAssignments = await db.UserRoles
                .Where(userRole => userIds.Contains(userRole.UserId))
                .Join(db.Roles, userRole => userRole.RoleId, role => role.Id, (userRole, role) => new { userRole.UserId, RoleName = role.Name! })
                .ToListAsync(cancellationToken);
            var identityRolesByUserId = roleAssignments
                .GroupBy(role => role.UserId)
                .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)group.Select(role => role.RoleName).ToList());

            return musicians
                .Select(musician =>
                {
                    var userId = musician.ApplicationUser!.Id;
                    var organizationId = organizationByBandId.GetValueOrDefault(musician.BandId);
                    var memberships = membershipsByUserId.TryGetValue(userId, out var userMemberships)
                        ? userMemberships.Where(m => m.OrganizationId == organizationId)
                        : null;
                    return new Result(musician, AuthResolver.EffectiveRoles(identityRolesByUserId.GetValueOrDefault(userId, []), memberships));
                })
                .ToList();
        }
    }
}