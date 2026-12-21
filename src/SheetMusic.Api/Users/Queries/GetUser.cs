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

/// <param name="userId">The user to fetch.</param>
/// <param name="visibleOrganizationIds">
/// Organizations whose memberships may be returned, or <c>null</c> to return all of them (the user viewing themselves).
/// </param>
public class GetUser(Guid userId, IReadOnlySet<Guid>? visibleOrganizationIds = null) : IRequest<GetUser.Result>
{
    public Guid UserId { get; } = userId;
    public IReadOnlySet<Guid>? VisibleOrganizationIds { get; } = visibleOrganizationIds;

    public record Result(ApplicationUser User, IReadOnlyList<string> Roles, IReadOnlyList<MusicPart> Parts, IReadOnlyList<Membership> Memberships);

    public class Handler(UserManager<ApplicationUser> userManager, SheetMusicContext db) : IRequestHandler<GetUser, Result>
    {
        public async Task<Result> Handle(GetUser request, CancellationToken cancellationToken)
        {
            var user = await userManager.FindByIdAsync(request.UserId.ToString())
                ?? throw new NotFoundError($"users/{request.UserId}", "User not found");

            IReadOnlyList<string> allRoles = [.. await userManager.GetRolesAsync(user)];
            var hasMembershipRows = await db.Memberships.AnyAsync(membership => membership.UserId == request.UserId, cancellationToken);
            IReadOnlyList<string> roles;
            if (request.VisibleOrganizationIds is { } organizationIds)
            {
                var organizationIdList = organizationIds.ToList();
                // Users without Membership rows are placed by their Identity roles, as in AuthResolver.
                roles = hasMembershipRows
                    ? await db.Memberships
                        .Where(m => m.UserId == request.UserId && organizationIdList.Contains(m.OrganizationId))
                        .Select(m => m.Role)
                        .Distinct()
                        .ToListAsync(cancellationToken)
                    : [.. allRoles.Intersect(RoleMembershipMapping.RoleNamesIn(organizationIdList), StringComparer.OrdinalIgnoreCase)];
            }
            else
            {
                var membershipRoles = hasMembershipRows
                    ? await db.Memberships
                        .Where(m => m.UserId == request.UserId)
                        .Select(m => new TenantMembership(m.OrganizationId, m.BandId, m.Role))
                        .ToListAsync(cancellationToken)
                    : null;
                roles = AuthResolver.EffectiveRoles(allRoles, membershipRoles);
            }
            var parts = await db.Musicians
                .Where(musician => musician.ApplicationUserId == request.UserId)
                .SelectMany(musician => musician.MusicianMusicParts)
                .Include(musicianPart => musicianPart.MusicPart)
                .ThenInclude(part => part.Aliases)
                .OrderBy(musicianPart => musicianPart.MusicPart.SortOrder)
                .Select(musicianPart => musicianPart.MusicPart)
                .ToListAsync(cancellationToken);

            var memberships = hasMembershipRows
                ? await GetMembershipRowsAsync(request, cancellationToken)
                : await DeriveMembershipsFromRolesAsync(request, allRoles, cancellationToken);

            return new Result(user, roles.ToList(), parts, memberships);
        }

        private async Task<List<Membership>> GetMembershipRowsAsync(GetUser request, CancellationToken cancellationToken)
        {
            var membershipQuery = db.Memberships
                .Include(membership => membership.Organization)
                .Include(membership => membership.Band)
                .Where(membership => membership.UserId == request.UserId
                    && !membership.Organization.Inactive
                    && (membership.Band == null || !membership.Band.Inactive));

            if (request.VisibleOrganizationIds is { } visible)
            {
                var visibleIds = visible.ToList();
                membershipQuery = membershipQuery.Where(membership => visibleIds.Contains(membership.OrganizationId));
            }

            return await membershipQuery.ToListAsync(cancellationToken);
        }

        /// <summary>
        /// Same fallback as <see cref="AuthResolver"/> until #515: a user with no Membership rows reaches the tenants
        /// its Identity roles map to via <see cref="RoleMembershipMapping"/>, so the response matches its actual access.
        /// </summary>
        private async Task<List<Membership>> DeriveMembershipsFromRolesAsync(GetUser request, IEnumerable<string> roles, CancellationToken cancellationToken)
        {
            var scopes = roles
                .Select(role => RoleMembershipMapping.TryGetScope(role, out var scope) ? scope : null)
                .OfType<RoleMembershipScope>()
                .Where(scope => request.VisibleOrganizationIds is not { } visible || visible.Contains(scope.OrganizationId))
                .ToList();
            if (scopes.Count == 0)
                return [];

            var organizationIds = scopes.Select(scope => scope.OrganizationId).Distinct().ToList();
            var organizations = await db.Organizations
                .Include(organization => organization.Bands)
                .Where(organization => organizationIds.Contains(organization.Id) && !organization.Inactive)
                .ToDictionaryAsync(organization => organization.Id, cancellationToken);

            var memberships = new List<Membership>();
            foreach (var scope in scopes)
            {
                if (!organizations.TryGetValue(scope.OrganizationId, out var organization))
                    continue;

                var band = scope.BandId is { } bandId ? organization.Bands.FirstOrDefault(b => b.Id == bandId && !b.Inactive) : null;
                if (scope.BandId is not null && band is null)
                    continue;

                var membership = RoleMembershipMapping.CreateMembership(request.UserId, scope);
                membership.Organization = organization;
                membership.Band = band;
                memberships.Add(membership);
            }

            return memberships;
        }
    }
}
