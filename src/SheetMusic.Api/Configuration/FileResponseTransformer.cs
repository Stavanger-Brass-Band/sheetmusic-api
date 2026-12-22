using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Linq;

namespace SheetMusic.Api.Configuration;

/// <summary>Applies <see cref="ProducesFileAttribute"/> to the operation's 200 response.</summary>
public class FileResponseTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var file = context.Description.ActionDescriptor.EndpointMetadata.OfType<ProducesFileAttribute>().FirstOrDefault();

        if (file is not null && operation.Responses?["200"] is OpenApiResponse response)
        {
            response.Content = file.ContentTypes.ToDictionary(
                contentType => contentType,
                IOpenApiMediaType (_) => new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } });
        }

        return Task.CompletedTask;
    }
}
