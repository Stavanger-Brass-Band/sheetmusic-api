using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SheetMusic.Api.OData;
using SheetMusic.Api.OData.MVC;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// <see cref="ODataQueryParams"/> is bound by <see cref="ODataParamResolver"/> from flat, string based query
/// parameters such as <c>$orderby=title desc</c>. The native OpenAPI generator however sees it as a complex
/// type and documents it either as a single object shaped parameter or as one parameter per property, neither
/// of which the binder reads. Clients would consequently send serialized JSON (for example
/// <c>$orderBy=[{"field":"title","direction":0}]</c>), which is rejected as an invalid clause. This transformer
/// replaces those parameters with the ones each endpoint supports, as declared by
/// <see cref="ODataCapabilitiesAttribute{TQuery}"/>.
/// </summary>
public class ODataQueryParamsTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.Parameters == null)
            return Task.CompletedTask;

        var generatedNames = context.Description.ParameterDescriptions
            .Where(IsODataQueryParam)
            .Select(p => p.Name)
            .ToHashSet();

        if (generatedNames.Count == 0)
            return Task.CompletedTask;

        foreach (var parameter in operation.Parameters.Where(p => generatedNames.Contains(p.Name!)).ToList())
            operation.Parameters.Remove(parameter);

        var capabilities = context.Description.ActionDescriptor.EndpointMetadata.OfType<IODataCapabilitiesMetadata>().SingleOrDefault()?.Capabilities
            ?? throw new InvalidOperationException($"{context.Description.ActionDescriptor.DisplayName} takes OData parameters but declares no ODataCapabilities.");

        foreach (var (name, description, type) in Describe(capabilities))
        {
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name,
                In = ParameterLocation.Query,
                Required = false,
                Description = description,
                Schema = new OpenApiSchema { Type = type }
            });
        }

        return Task.CompletedTask;
    }

    private static IEnumerable<(string Name, string Description, JsonSchemaType Type)> Describe(ODataCapabilities capabilities)
    {
        if (capabilities.SearchFields.Count > 0)
            yield return ("$search", $"Free text search in {string.Join(", ", capabilities.SearchFields)}.", JsonSchemaType.String);

        if (capabilities.FilterFields.Count > 0)
            yield return ("$filter", $"OData filter expression on the fields {string.Join(", ", capabilities.FilterFields)}, for example \"{capabilities.FilterExample}\".", JsonSchemaType.String);

        if (capabilities.OrderByFields.Count > 0)
            yield return ("$orderby", $"Comma separated sort clauses on the format \"field [asc|desc]\" on the fields {string.Join(", ", capabilities.OrderByFields)}, for example \"{capabilities.OrderByExample}\".", JsonSchemaType.String);

        if (capabilities.Paging)
        {
            yield return ("$top", "Maximum number of rows to return. Must be at least 1.", JsonSchemaType.Integer);
            yield return ("$skip", "Number of rows to skip before returning results.", JsonSchemaType.Integer);
        }

        if (capabilities.Expand.Count > 0)
            yield return ("$expand", $"Comma separated list of related collections to include. Supported values: {string.Join(", ", capabilities.Expand)}.", JsonSchemaType.String);
    }

    /// <summary>
    /// Depending on the binding source, ApiExplorer either reports the whole <see cref="ODataQueryParams"/>
    /// object as one parameter or flattens it into one parameter per (nested) property. Both shapes are wrong,
    /// so both are matched through the parameter descriptor they all originate from.
    /// </summary>
    private static bool IsODataQueryParam(ApiParameterDescription parameter) =>
        parameter.ParameterDescriptor?.ParameterType == typeof(ODataQueryParams)
        || parameter.ModelMetadata?.ModelType == typeof(ODataQueryParams)
        || parameter.ModelMetadata?.ContainerType == typeof(ODataQueryParams);
}
