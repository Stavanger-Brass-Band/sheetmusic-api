using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Search;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts.Queries;

public class SearchForPart(params string[] searchFragments) : IRequest<MusicPart?>
{
    public string[] SearchFragments { get; } = searchFragments;

    public class Handler(IIndexAdminService indexAdminService, SheetMusicContext db, ITenantContext tenantContext, ILogger<SearchForPart.Handler> logger) : IRequestHandler<SearchForPart, MusicPart?>
    {
        public async Task<MusicPart?> Handle(SearchForPart request, CancellationToken cancellationToken)
        {
            var filter = PartSearchFilter.ForOrganizations(tenantContext.OrganizationIds);
            if (filter is null) return null;
            var searchText = PartSearchQuery.Build(request.SearchFragments);
            if (searchText is null) return null;

            // The index only ranks near matches, so it can put a similar part ahead of the exact one (#596).
            var searchTerm = string.Join(' ', request.SearchFragments).Trim();
            var exactPart = await FindExactMatchAsync(searchTerm, cancellationToken);
            if (exactPart is not null)
            {
                logger.LogInformation("Search for '{SearchTerm}' exactly matched '{PartName}'", searchTerm, exactPart.Name);
                return exactPart;
            }

            // Search failures are deliberately not caught: ErrorHandlerMiddleware logs them and returns a server error.
            var client = indexAdminService.GetQueryClient<PartIndex>();
            var options = new SearchOptions { QueryType = SearchQueryType.Full, SearchMode = SearchMode.All, Filter = filter };
            var searchResult = await client.SearchAsync<PartIndex>(searchText, options, cancellationToken);
            var foundPart = searchResult.Value.GetResults().FirstOrDefault();

            logger.LogInformation("Search for '{SearchTerm}' resulted in '{PartName}'", searchText, foundPart?.Document.PartName ?? string.Empty);

            if (foundPart == null) return null;

            var foundPartId = Guid.Parse(foundPart.Document.Id);

            return await db.MusicParts
                .Include(a => a.Aliases)
                .FirstOrDefaultAsync(p => p.Id == foundPartId, cancellationToken: cancellationToken);
        }

        /// <summary>
        /// An indexable part with this name or, failing that, this enabled alias; ignores case. Names and aliases are
        /// only unique per organization, so a caller in several can have more than one match: the lowest id wins.
        /// </summary>
        private async Task<MusicPart?> FindExactMatchAsync(string searchTerm, CancellationToken cancellationToken)
        {
            var term = searchTerm.ToLower();
            // The tenant query filters limit this to the same organizations as the index filter.
            var indexableParts = db.MusicParts
                .Include(p => p.Aliases)
                .Where(p => p.Indexable)
                .OrderBy(p => p.Id);

            return await indexableParts.FirstOrDefaultAsync(p => p.Name.ToLower() == term, cancellationToken)
                ?? await indexableParts.FirstOrDefaultAsync(p => p.Aliases.Any(a => a.Enabled && a.Alias.ToLower() == term), cancellationToken);
        }
    }
}
