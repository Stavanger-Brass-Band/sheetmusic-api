using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Queries;

/// <param name="partIdentifier">Part id, name or enabled alias.</param>
/// <param name="organizationId">
/// Only match parts owned by this organization. Set this when the part is to be used with a set, so that the set's
/// organization decides; null matches any of the caller's organizations.
/// </param>
public class GetMusicPart(string partIdentifier, Guid? organizationId = null) : IRequest<MusicPart?>
{
    public string PartIdentifier { get; } = partIdentifier;
    public Guid? OrganizationId { get; } = organizationId;

    public class Handler(SheetMusicContext db, ITenantContext tenantContext) : IRequestHandler<GetMusicPart, MusicPart?>
    {
        public async Task<MusicPart?> Handle(GetMusicPart request, CancellationToken cancellationToken)
        {
            MusicPart? result = null;
            var parts = request.OrganizationId is { } organizationId
                ? db.MusicParts.Where(p => p.OrganizationId == organizationId)
                : db.MusicParts;

            if (Guid.TryParse(request.PartIdentifier, out var guid))
            {
                result = await parts
                    .Include(p => p.Aliases)
                    .FirstOrDefaultAsync(p => p.Id == guid, cancellationToken: cancellationToken);
            }
            else
            {
                var partNameLower = request.PartIdentifier.ToLower();
                // Part names are only unique per organization, so name/alias lookups are scoped to the caller's organizations.
                var restrictToOrganizations = tenantContext.IsAuthenticated;
                var organizationIds = tenantContext.OrganizationIds.ToArray();

                var canonicalPart = await parts
                    .Include(p => p.Aliases)
                    .OrderBy(p => p.Id)
                    .FirstOrDefaultAsync(p => (!restrictToOrganizations || organizationIds.Contains(p.OrganizationId)) && p.Name.ToLower() == partNameLower, cancellationToken);
                if (canonicalPart is not null)
                    return canonicalPart;

                var query = from mp in parts
                            from mpa in mp.Aliases.DefaultIfEmpty()
                            where (!restrictToOrganizations || organizationIds.Contains(mp.OrganizationId)) &&
                                 (mp.Name.ToLower() == partNameLower ||
                                 (mpa.Alias.ToLower() == partNameLower && mpa.Enabled))
                            select mp;

                var part = await query.Include(p => p.Aliases).OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);

                return part;
            }

            return result;
        }
    }
}
