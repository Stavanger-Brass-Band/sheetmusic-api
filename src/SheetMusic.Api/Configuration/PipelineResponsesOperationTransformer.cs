using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Documents the responses produced by the request pipeline rather than the action: 401 and 403 from authorization
/// and 429 from rate limiting. All of these have an empty body. A response declared on the action is left as it is,
/// apart from removing bodies from 204/304, correcting media types that <c>[Produces]</c> gets wrong, dropping the
/// duplicate <c>text/json</c> and non-string <c>text/plain</c> entries of 4xx/5xx responses and adding the plain text
/// body asked for by <see cref="AlsoProducesPlainTextAttribute"/>.
/// </summary>
public class PipelineResponsesOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        operation.Responses ??= [];

        if (!metadata.OfType<IAllowAnonymous>().Any())
        {
            var authorization = metadata.OfType<IAuthorizeData>().ToList();

            if (authorization.Count > 0)
                operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Unauthorized" });

            if (authorization.Any(data => data.Policy is not null || data.Roles is not null))
                operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Forbidden" });
        }

        if (metadata.OfType<EnableRateLimitingAttribute>().Any())
            operation.Responses.TryAdd("429", new OpenApiResponse { Description = "Too Many Requests" });

        foreach (var (status, response) in operation.Responses)
        {
            // Class-level [Produces] otherwise advertises a media type for responses that never have a body.
            if (status is "204" or "304" && response is OpenApiResponse bodiless)
                bodiless.Content = null;
            else
                CorrectMediaType(status, response, context);
        }

        foreach (var text in metadata.OfType<AlsoProducesPlainTextAttribute>())
        {
            if (operation.Responses.TryGetValue(text.StatusCode.ToString(), out var response) && response is OpenApiResponse declared)
            {
                declared.Content ??= new Dictionary<string, IOpenApiMediaType>();
                declared.Content["text/plain"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String } };
            }
        }

        return Task.CompletedTask;
    }

    // [Produces] applies its media type to every declared response, including file downloads' errors and images.
    private static void CorrectMediaType(string status, IOpenApiResponse response, OpenApiOperationTransformerContext context)
    {
        if (response.Content is not { } content)
            return;

        if (status.StartsWith('4') || status.StartsWith('5'))
        {
            foreach (var mediaType in new[] { "application/pdf", "application/zip" })
            {
                // A problem+json declaration on the action is already accurate, so there is nothing to replace it with.
                if (content.Remove(mediaType, out var body) && !content.ContainsKey("application/problem+json"))
                    content["application/json"] = body;
            }

            RemoveRedundantErrorMediaTypes(content);
        }
        else if (context.Description.SupportedResponseTypes.Any(type => type.StatusCode.ToString() == status && type.Type == typeof(Stream))
            && content.Remove("application/json", out var file))
        {
            content["image/*"] = file;
        }
    }

    // MVC lists an error body once per output formatter. A schema-less or string text/plain body is kept.
    private static void RemoveRedundantErrorMediaTypes(IDictionary<string, IOpenApiMediaType> content)
    {
        foreach (var mediaType in new[] { "text/json", "text/plain" })
        {
            if (!content.TryGetValue(mediaType, out var body))
                continue;

            // The schema may be a reference here, so compare its type rather than the schema class.
            if (mediaType == "text/plain" && (body.Schema is null || body.Schema.Type?.HasFlag(JsonSchemaType.String) == true))
                continue;

            content.Remove(mediaType);
            content.TryAdd("application/json", body);
        }
    }
}
