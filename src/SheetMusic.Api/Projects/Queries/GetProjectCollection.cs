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

namespace SheetMusic.Api.Projects.Queries;

public class GetProjectCollection(ODataQueryParams? queryParams) : IRequest<List<Project>>, IODataDocumentedQuery
{
    private static readonly Action<ODataFieldMapping<Project>> FieldMapping = m =>
    {
        m.MapField("startDate", p => p.StartDate);
        m.MapField("endDate", p => p.EndDate);
        m.MapField("name", p => p.Name);
    };

    public static ODataCapabilities ODataCapabilities => new()
    {
        SearchFields = ["name"],
        FilterFields = ODataCapabilities.FieldsOf(FieldMapping),
        FilterExample = "name eq 'Christmas concert'",
        OrderByFields = ODataCapabilities.FieldsOf(FieldMapping),
        OrderByExample = "startDate desc",
        Paging = true
    };

    public ODataQueryParams? QueryParams { get; } = queryParams;

    public class Handler(SheetMusicContext db, ActiveBandScope bandScope) : IRequestHandler<GetProjectCollection, List<Project>>
    {
        public async Task<List<Project>> Handle(GetProjectCollection request, CancellationToken cancellationToken)
        {
            var query = db.Projects.AsQueryable();
            if (bandScope.GetListScope().BandId is { } bandId)
                query = query.Where(p => p.BandId == bandId);

            if (request.QueryParams != null && request.QueryParams.HasFilter)
                query = query.ApplyODataFilters(request.QueryParams, FieldMapping);

            if (request.QueryParams != null && request.QueryParams.HasSearch)
            {
                var term = request.QueryParams.Search ?? "";
                query = query.Where(p => p.Name.Contains(term));
            }

            if (request.QueryParams != null && request.QueryParams.OrderBy.Any())
                query = query.ApplyODataOrderBy(request.QueryParams, FieldMapping);

            if (request.QueryParams?.Skip is not null)
                query = query.Skip(request.QueryParams.Skip.Value);

            if (request.QueryParams?.Top is not null)
                query = query.Take(request.QueryParams.Top.Value);

            return await query.ToListAsync(cancellationToken);
        }
    }
}
