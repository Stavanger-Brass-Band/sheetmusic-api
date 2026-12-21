using Azure.Search.Documents;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Parts;

/// <summary>Builds the tenant filter every <see cref="PartIndex"/> query must apply (#511).</summary>
public static class PartSearchFilter
{
    /// <summary>
    /// An OData filter restricting results to <paramref name="organizationIds"/>, or <c>null</c> when there are none:
    /// a caller without organizations must not query the index at all (fail closed).
    /// </summary>
    public static string? ForOrganizations(IEnumerable<Guid> organizationIds)
    {
        var ids = organizationIds.Select(id => id.ToString()).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            return null;

        return SearchFilter.Create($"search.in(organizationId, {string.Join(",", ids)}, ',')");
    }
}
