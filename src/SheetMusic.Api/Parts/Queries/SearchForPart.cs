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

    public class Handler(IIndexAdminService indexAdminService,     SheetMusicContext db, ITenantContext tenantContext, ILogger<SearchForPart.Handler> logger) : IRequestHandler<SearchForPart, MusicPart?>
    {
        public async Task<MusicPart?> Handle(SearchForPart request, CancellationToken cancellationToken)
        {
                var filter = PartSearchFilter.ForOrganizations(tenantContext.OrganizationIds);
                if (filter is null) return null;
            var client = indexAdminService.GetQueryClient<PartIndex>();

            try
            {
                var searchTerm = string.Join(" AND ", request.SearchFragments)
                    .Replace("[", "l")
                    .Replace("]", "l")
                    .Replace("'", "")
                    .Replace("`", "");

                var options = new SearchOptions { QueryType = SearchQueryType.Full, SearchMode = SearchMode.All, Filter = filter };
                var searchResult = await client.SearchAsync<PartIndex>($"{searchTerm}~", options, cancellationToken);
                var foundPart = searchResult.Value.GetResults().FirstOrDefault();

                logger.LogInformation("Search for '{SearchTerm}' resulted in '{PartName}'", searchTerm, foundPart?.Document.PartName ?? string.Empty);

                if (foundPart == null) return null;

                var foundPartId = Guid.Parse(foundPart.Document.Id);

                var part = await db.MusicParts
                    .Include(a => a.Aliases)
                    .FirstOrDefaultAsync(p => p.Id == foundPartId, cancellationToken: cancellationToken);

                return part;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Search failed for terms: {Terms}", string.Join(", ", request.SearchFragments));
                return null;
            }
        }
    }
}
