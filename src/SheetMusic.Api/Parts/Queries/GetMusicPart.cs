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

public class GetMusicPart(string partIdentifier) : IRequest<MusicPart?>
{
    public string PartIdentifier { get; } = partIdentifier;

    public class Handler(SheetMusicContext db, ITenantContext tenantContext) : IRequestHandler<GetMusicPart, MusicPart?>
    {
        public async Task<MusicPart?> Handle(GetMusicPart request, CancellationToken cancellationToken)
        {
            MusicPart? result = null;

            if (Guid.TryParse(request.PartIdentifier, out var guid))
            {
                result = await db.MusicParts
                    .Include(p => p.Aliases)
                    .FirstOrDefaultAsync(p => p.Id == guid, cancellationToken: cancellationToken);
            }
            else
            {
                var partNameLower = request.PartIdentifier.ToLower();
                // Part names are only unique per organization, so name/alias lookups are scoped to the caller's organizations.
                var restrictToOrganizations = tenantContext.IsAuthenticated;
                var organizationIds = tenantContext.OrganizationIds.ToArray();

                var canonicalPart = await db.MusicParts
                    .Include(p => p.Aliases)
                    .OrderBy(p => p.Id)
                    .FirstOrDefaultAsync(p => (!restrictToOrganizations || organizationIds.Contains(p.OrganizationId)) && p.Name.ToLower() == partNameLower, cancellationToken);
                if (canonicalPart is not null)
                    return canonicalPart;

                var query = from mp in db.MusicParts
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
