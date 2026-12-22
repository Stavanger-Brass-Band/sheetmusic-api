using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Linq;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Corrects response content that ApiExplorer infers from <c>[Produces]</c>: some statuses never have a body, and
/// errors are always written as JSON, whatever the success response of the action is.
/// </summary>
public class ResponseContentTransformer : IOpenApiOperationTransformer
{
    // 401 and 429 are written by the authentication and rate limiting middleware without a body.
    private static readonly string[] BodylessStatusCodes = ["204", "304", "401", "429"];

    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        foreach (var (statusCode, response) in operation.Responses ?? [])
        {
            if (response.Content is not { Count: > 0 } content)
                continue;

            if (BodylessStatusCodes.Contains(statusCode))
            {
                content.Clear();
            }
            else if (statusCode[0] is '4' or '5')
            {
                var mediaType = content.Values.First();
                content.Clear();
                content["application/json"] = mediaType;
            }
        }

        return Task.CompletedTask;
    }
}
