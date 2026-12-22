using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.OData;
using SheetMusic.Api.OData.Expression;
using SheetMusic.Api.OData.Extensions;
using SheetMusic.Api.OData.MVC;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Queries;

public class GetSets(ODataQueryParams queryParams, Guid? categoryId = null, bool includeProjects = false) : IRequest<List<SheetMusicSet>>, IODataDocumentedQuery
{
    private static readonly Action<ODataFieldMapping<SheetMusicSet>> FieldMapping = m =>
    {
        m.MapField("archiveNumber", s => s.ArchiveNumber);
        m.MapField("title", s => s.Title);
        m.MapField("composer", s => s.Composer);
        m.MapField("arranger", s => s.Arranger);
        m.MapField("soleSellingAgent", s => s.SoleSellingAgent);
    };

    public static ODataCapabilities ODataCapabilities => new()
    {
        SearchFields = ["archiveNumber", "title", "composer", "arranger"],
        FilterFields = ODataCapabilities.FieldsOf(FieldMapping),
        FilterExample = "archiveNumber gt 100",
        OrderByFields = ODataCapabilities.FieldsOf(FieldMapping),
        OrderByExample = "composer asc,title desc",
        Paging = true,
        Expand = ["parts", "projects"]
    };

    public ODataQueryParams QueryParams { get; } = queryParams;
    public Guid? CategoryId { get; } = categoryId;
    public bool IncludeProjects { get; } = includeProjects;

    public class Handler(SheetMusicContext db, ActiveBandScope bandScope) : IRequestHandler<GetSets, List<SheetMusicSet>>
    {
        public async Task<List<SheetMusicSet>> Handle(GetSets request, CancellationToken cancellationToken)
        {
            IQueryable<SheetMusicSet> baseQuery = db.SheetMusicSets;
            if (bandScope.GetListScope().OrganizationId is { } organizationId)
                baseQuery = baseQuery.Where(s => s.OrganizationId == organizationId);

            if (request.QueryParams.HasFilter)
                baseQuery = baseQuery.ApplyODataFilters(request.QueryParams, FieldMapping);

            if (request.QueryParams.HasSearch)
            {
                var term = request.QueryParams.Search ?? "";

                baseQuery = baseQuery.Where(set =>
                    set.ArchiveNumber.ToString().Contains(term) ||
                    set.Title.Contains(term) ||
                    (set.Arranger != null && set.Arranger.Contains(term)) ||
                    (set.Composer != null && set.Composer.Contains(term)));
            }

            if (request.CategoryId.HasValue)
                baseQuery = baseQuery.Where(set => set.Categories.Any(c => c.CategoryId == request.CategoryId.Value));

            if (request.QueryParams.OrderBy.Any())
            {
                if (string.Equals(request.QueryParams.OrderBy[0].Field, "title", StringComparison.OrdinalIgnoreCase))
                    baseQuery = baseQuery.OrderBy(s => s.Title == "").ApplyODataOrderBy(request.QueryParams, FieldMapping, preserveExistingOrder: true);
                else
                    baseQuery = baseQuery.ApplyODataOrderBy(request.QueryParams, FieldMapping);
            }
            else
            {
                baseQuery = baseQuery.OrderBy(s => s.ArchiveNumber);
            }

            if (request.QueryParams.Skip.HasValue)
                baseQuery = baseQuery.Skip(request.QueryParams.Skip.Value);

            if (request.QueryParams.Top.HasValue)
                baseQuery = baseQuery.Take(request.QueryParams.Top.Value);

            IQueryable<SheetMusicSet> query = baseQuery
                .Include(s => s.Parts)
                    .ThenInclude(p => p.Part)
                .Include(s => s.Categories)
                    .ThenInclude(c => c.Category);

            if (request.IncludeProjects)
                query = query.Include(s => s.ProjectConnections)
                    .ThenInclude(connection => connection.Project);

            return await query.AsSplitQuery().ToListAsync(cancellationToken);
        }
    }
}
