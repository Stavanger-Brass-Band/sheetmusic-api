using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Resolves the catalogue resources available to the current user from the user's tenant memberships:
/// <list type="bullet">
/// <item>An organization-wide Admin, Noteansvarlig or Arkivleser sees the whole archive of that organization, and nothing of other organizations.</item>
/// <item>Anyone in an organization sees score and always-display parts of that organization's sets.</item>
/// <item>A band Musikant sees the parts they play in a band on sets that are on an active project of that same band.
/// A set on active projects in several of the user's bands shows the union of the parts they play in those bands.</item>
/// </list>
/// </summary>
public class CatalogAccessService(SheetMusicContext db, ITenantContext tenant, AuthResolver authResolver)
{
    /// <summary>Gets the current catalogue user's identifier.</summary>
    public Guid? CurrentUserId => tenant.UserId;

    /// <summary>Filters sets to the catalogue resources visible to the current user.</summary>
    public IQueryable<SheetMusicSet> FilterAccessibleSets(IQueryable<SheetMusicSet> sets) =>
        FilterSets(sets, CatalogScope.For(tenant.UserId, tenant.Memberships));

    /// <summary>Filters set parts to the catalogue resources visible to the current user.</summary>
    public IQueryable<SheetMusicPart> FilterAccessibleParts(IQueryable<SheetMusicPart> parts) =>
        FilterParts(parts, CatalogScope.For(tenant.UserId, tenant.Memberships));

    /// <summary>Gets whether the current user can access the specified set.</summary>
    public Task<bool> CanAccessSetAsync(Guid setId, CancellationToken cancellationToken = default) =>
        FilterAccessibleSets(db.SheetMusicSets).AnyAsync(set => set.Id == setId, cancellationToken);

    /// <summary>Gets whether the current user can access the specified part on a set.</summary>
    public async Task<bool> CanAccessPartAsync(Guid setId, Guid musicPartId, CancellationToken cancellationToken = default) =>
        await FilterAccessibleSets(db.SheetMusicSets).AnyAsync(set => set.Id == setId, cancellationToken) &&
        await FilterAccessibleParts(db.SheetMusicParts).AnyAsync(part =>
            part.SetId == setId && part.MusicPartId == musicPartId,
            cancellationToken);

    /// <summary>
    /// Gets whether a user can currently access the specified part on a set. The user's memberships are loaded
    /// because the caller (a download token holder) is not the authenticated request user.
    /// </summary>
    public async Task<bool> CanUserAccessPartAsync(Guid userId, Guid setId, Guid musicPartId, CancellationToken cancellationToken = default)
    {
        var scope = CatalogScope.For(userId, await authResolver.GetMembershipsAsync(userId));

        return await FilterParts(db.SheetMusicParts, scope).AnyAsync(part =>
            part.SetId == setId && part.MusicPartId == musicPartId,
            cancellationToken);
    }

    /// <summary>Gets whether the current user can access a project of <paramref name="bandId"/> running between the dates.</summary>
    public bool CanAccessProject(Guid bandId, DateTime startDate, DateTime endDate)
    {
        if (tenant.GetBandOrganizationId(bandId) is { } organizationId &&
            (tenant.HasOrgRole(organizationId, Roles.Admin) ||
             tenant.HasOrgRole(organizationId, Roles.Noteansvarlig) ||
             tenant.HasOrgRole(organizationId, Roles.Arkivleser)))
        {
            return true;
        }

        if (tenant.HasBandRole(bandId, Roles.Prosjektleder))
            return true;

        var now = DateTime.UtcNow;
        return tenant.HasBandRole(bandId, Roles.Musikant) && startDate <= now && endDate >= now;
    }

    /// <summary>Filters set identifiers to the catalogue resources visible to the current user.</summary>
    public async Task<HashSet<Guid>> GetAccessibleSetIdsAsync(IEnumerable<Guid> setIds, CancellationToken cancellationToken = default)
    {
        var ids = setIds.ToList();
        return [.. await FilterAccessibleSets(db.SheetMusicSets)
            .Where(set => ids.Contains(set.Id))
            .Select(set => set.Id)
            .ToListAsync(cancellationToken)];
    }

    /// <summary>Filters part relationship identifiers to the catalogue resources visible to the current user.</summary>
    public async Task<HashSet<Guid>> GetAccessiblePartIdsAsync(IEnumerable<Guid> setIds, CancellationToken cancellationToken = default)
    {
        var ids = setIds.ToList();
        return [.. await FilterAccessibleParts(db.SheetMusicParts)
            .Where(part => ids.Contains(part.SetId))
            .Select(part => part.Id)
            .ToListAsync(cancellationToken)];
    }

    private IQueryable<SheetMusicSet> FilterSets(IQueryable<SheetMusicSet> sets, CatalogScope scope)
    {
        if (scope.IsEmpty)
            return sets.Where(_ => false);

        var archiveOrganizationIds = scope.ArchiveOrganizationIds;
        var organizationIds = scope.OrganizationIds;
        var musikantParts = FilterMusikantParts(db.SheetMusicParts, scope);

        return sets.Where(set =>
            archiveOrganizationIds.Contains(set.OrganizationId) ||
            organizationIds.Contains(set.OrganizationId) && set.Parts.Any(part => part.Part.AlwaysDisplay || part.Part.IsScore) ||
            musikantParts.Any(part => part.SetId == set.Id));
    }

    private IQueryable<SheetMusicPart> FilterParts(IQueryable<SheetMusicPart> parts, CatalogScope scope)
    {
        if (scope.IsEmpty)
            return parts.Where(_ => false);

        var archiveOrganizationIds = scope.ArchiveOrganizationIds;
        var organizationIds = scope.OrganizationIds;
        var musikantParts = FilterMusikantParts(db.SheetMusicParts, scope);

        return parts.Where(part =>
            archiveOrganizationIds.Contains(part.Set.OrganizationId) ||
            organizationIds.Contains(part.Set.OrganizationId) && (part.Part.AlwaysDisplay || part.Part.IsScore) ||
            musikantParts.Any(musikantPart => musikantPart.Id == part.Id));
    }

    /// <summary>
    /// Parts the user plays in a band, on sets that are on an active project of that same band. A part matches an
    /// assignment in the band by instrument group, or, for parts without a group, directly when indexable.
    /// </summary>
    private IQueryable<SheetMusicPart> FilterMusikantParts(IQueryable<SheetMusicPart> parts, CatalogScope scope)
    {
        if (scope.UserId is not { } userId || scope.MusikantBandIds.Length == 0)
            return parts.Where(_ => false);

        var musikantBandIds = scope.MusikantBandIds;
        var now = DateTime.UtcNow;
        var assignments = db.Set<MusicianMusicPart>()
            .Where(assignment => assignment.Musician.ApplicationUserId == userId);

        return parts.Where(part => part.Set.ProjectConnections.Any(connection =>
            connection.Project.StartDate <= now && connection.Project.EndDate >= now &&
            musikantBandIds.Contains(connection.Project.BandId) &&
            assignments.Any(assignment =>
                assignment.Musician.BandId == connection.Project.BandId &&
                (part.Part.InstrumentGroup != null && assignment.MusicPart.InstrumentGroup == part.Part.InstrumentGroup ||
                 part.Part.InstrumentGroup == null && part.Part.Indexable && assignment.MusicPartId == part.MusicPartId))));
    }

    /// <summary>What a user's memberships let them reach in the catalogue.</summary>
    private sealed record CatalogScope(Guid? UserId, Guid[] OrganizationIds, Guid[] ArchiveOrganizationIds, Guid[] MusikantBandIds)
    {
        private static readonly string[] ArchiveRoles = [Roles.Admin, Roles.Noteansvarlig, Roles.Arkivleser];

        public bool IsEmpty => UserId is null || OrganizationIds.Length == 0;

        public static CatalogScope For(Guid? userId, IReadOnlyList<TenantMembership> memberships) => new(
            userId,
            [.. memberships.Select(m => m.OrganizationId).Distinct()],
            [.. memberships
                .Where(m => m.IsOrganizationWide && ArchiveRoles.Contains(m.Role, StringComparer.OrdinalIgnoreCase))
                .Select(m => m.OrganizationId)
                .Distinct()],
            [.. memberships
                .Where(m => m.BandId is not null && string.Equals(m.Role, Roles.Musikant, StringComparison.OrdinalIgnoreCase))
                .Select(m => m.BandId!.Value)
                .Distinct()]);
    }
}
