using SheetMusic.Api.OData.Expression;
using System;
using System.Collections.Generic;

namespace SheetMusic.Api.OData;

/// <summary>
/// The OData query options a list endpoint acts on, used to document it. Options left empty are ignored or
/// rejected by the endpoint and therefore not documented.
/// </summary>
public sealed record ODataCapabilities
{
    public IReadOnlyList<string> SearchFields { get; init; } = [];
    public IReadOnlyList<string> FilterFields { get; init; } = [];
    public string? FilterExample { get; init; }
    public IReadOnlyList<string> OrderByFields { get; init; } = [];
    public string? OrderByExample { get; init; }
    public bool Paging { get; init; }
    public IReadOnlyList<string> Expand { get; init; } = [];

    /// <summary>The query field names a handler's mapping accepts.</summary>
    public static IReadOnlyList<string> FieldsOf<T>(Action<ODataFieldMapping<T>> mapFields)
    {
        var mapping = new ODataFieldMapping<T>();
        mapFields(mapping);
        return [.. mapping.Mapping.Keys];
    }
}

/// <summary>A list query that describes the OData options its handler supports.</summary>
public interface IODataDocumentedQuery
{
    static abstract ODataCapabilities ODataCapabilities { get; }
}

/// <summary>Endpoint metadata read by the OpenAPI generator.</summary>
public interface IODataCapabilitiesMetadata
{
    ODataCapabilities Capabilities { get; }
}

/// <summary>Documents the OData parameters of an action from the query it sends.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ODataCapabilitiesAttribute<TQuery> : Attribute, IODataCapabilitiesMetadata
    where TQuery : IODataDocumentedQuery
{
    public ODataCapabilities Capabilities => TQuery.ODataCapabilities;
}
