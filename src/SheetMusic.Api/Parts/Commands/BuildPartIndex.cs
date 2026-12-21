using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Search;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Commands;

public class BuildPartIndex : IRequest
{
    public class Handler(IIndexAdminService indexAdminService, SheetMusicContext db) : IRequestHandler<BuildPartIndex>
    {
        public async Task Handle(BuildPartIndex request, CancellationToken cancellationToken)
        {
            await indexAdminService.ClearIndexAsync<PartIndex>();
            await indexAdminService.EnsureIndexAsync<PartIndex>();

            // The part index is shared by all organizations (one per environment) and this rebuild clears it first,
            // so it must read every organization's parts or an admin would wipe the others: IgnoreQueryFilters is
            // allowlisted here (#498, see SheetMusicContext). Each document carries its organizationId and every
            // query filters on the caller's organizations (#511, see PartSearchFilter).
            var dbParts = await db.MusicParts
                .IgnoreQueryFilters()
                .Include(mp => mp.Aliases)
                .ToListAsync(cancellationToken: cancellationToken);

            var indexParts = dbParts
                .Where(p => p.Indexable)
                .Select(p => new PartIndex
                {
                    Id = p.Id.ToString(),
                    PartName = p.Name,
                    OrganizationId = p.OrganizationId.ToString(),
                    Aliases = p.Aliases
                    .Where(a => a.Enabled)
                    .Select(pa => pa.Alias)
                    .ToArray()
                }).ToList();

            await indexAdminService.FillIndexAsync(indexParts);
        }
    }
}
