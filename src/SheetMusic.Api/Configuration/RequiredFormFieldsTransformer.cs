using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Configuration;

/// <summary>Applies <see cref="RequiredFormFieldsAttribute"/> to the operation's multipart request body.</summary>
public class RequiredFormFieldsTransformer : IOpenApiOperationTransformer
{
    private const string Multipart = "multipart/form-data";

    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var required = context.Description.ActionDescriptor.EndpointMetadata.OfType<RequiredFormFieldsAttribute>().FirstOrDefault();

        if (required is null)
            return Task.CompletedTask;

        if (operation.RequestBody is null)
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, IOpenApiMediaType>
                {
                    [Multipart] = new OpenApiMediaType
                    {
                        Schema = new OpenApiSchema
                        {
                            Type = JsonSchemaType.Object,
                            Properties = required.Fields.ToDictionary(
                                field => field,
                                IOpenApiSchema (_) => new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" })
                        }
                    }
                }
            };
        }

        if (operation.RequestBody is OpenApiRequestBody body && body.Content?[Multipart].Schema is OpenApiSchema schema)
        {
            body.Required = true;
            schema.Required = new HashSet<string>(required.Fields);
        }

        return Task.CompletedTask;
    }
}
