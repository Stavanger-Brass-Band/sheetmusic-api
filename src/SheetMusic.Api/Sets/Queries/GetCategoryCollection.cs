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

public class GetCategoryCollection(ODataQueryParams queryParams) : IRequest<List<Category>>, IODataDocumentedQuery
{
    private static readonly Action<ODataFieldMapping<Category>> FieldMapping = m =>
    {
        m.MapField("name", c => c.Name);
        m.MapField("inactive", c => c.Inactive);
    };

    // Always ordered by name and not paged, so only $filter is supported.
    public static ODataCapabilities ODataCapabilities => new()
    {
        FilterFields = ODataCapabilities.FieldsOf(FieldMapping),
        FilterExample = "inactive eq false"
    };

    public ODataQueryParams QueryParams { get; } = queryParams;

    public class Handler(SheetMusicContext db, ActiveBandScope bandScope) : IRequestHandler<GetCategoryCollection, List<Category>>
    {
        public async Task<List<Category>> Handle(GetCategoryCollection request, CancellationToken cancellationToken)
        {
            var query = db.Categories.AsQueryable();
            if (bandScope.GetListScope().OrganizationId is { } organizationId)
                query = query.Where(c => c.OrganizationId == organizationId);

            if (request.QueryParams != null && request.QueryParams.HasFilter)
            {
                query = query.ApplyODataFilters(request.QueryParams, FieldMapping);
            }

            return await query
                .OrderBy(c => c.Name)
                .ToListAsync(cancellationToken);
        }
    }
}
