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

namespace SheetMusic.Api.Sets.Queries;

public class GetSet(string setIdentifier) : IRequest<SheetMusicSet?>
{
    public string SetIdentifier { get; } = setIdentifier;

    public class Handler(SheetMusicContext db, ITenantContext tenantContext) : IRequestHandler<GetSet, SheetMusicSet?>
    {
        public async Task<SheetMusicSet?> Handle(GetSet request, CancellationToken cancellationToken)
        {
            SheetMusicSet? result = null;
            // Archive numbers and titles are only unique per organization, so identifier lookups are scoped to the caller's organizations.
            // Anonymous callers only reach token-protected downloads, where the token is bound to the set id.
            var restrictToOrganizations = tenantContext.IsAuthenticated;
            var organizationIds = tenantContext.OrganizationIds.ToArray();

            if (Guid.TryParse(request.SetIdentifier, out var guid))
            {
                result = await db.SheetMusicSets
                    .Include(s => s.Parts).ThenInclude(p => p.Part)
                    .Include(s => s.Categories).ThenInclude(c => c.Category)
                    .FirstOrDefaultAsync(set => set.Id == guid, cancellationToken: cancellationToken);
            }
            else if (int.TryParse(request.SetIdentifier, out var archiveNumber))
            {
                result = await db.SheetMusicSets
                    .Include(s => s.Parts).ThenInclude(p => p.Part)
                    .Include(s => s.Categories).ThenInclude(c => c.Category)
                    .FirstOrDefaultAsync(set => (!restrictToOrganizations || organizationIds.Contains(set.OrganizationId)) && set.ArchiveNumber == archiveNumber, cancellationToken: cancellationToken);
            }
            else
            {
                //ignore casing when comparing on title
                result = await db.SheetMusicSets
                    .Include(s => s.Parts).ThenInclude(p => p.Part)
                    .Include(s => s.Categories).ThenInclude(c => c.Category)
                    .OrderBy(set => set.Id)
                    .FirstOrDefaultAsync(set => (!restrictToOrganizations || organizationIds.Contains(set.OrganizationId)) && set.Title.ToLower() == request.SetIdentifier.ToLower(), cancellationToken: cancellationToken);
            }

            return result;
        }
    }
}
