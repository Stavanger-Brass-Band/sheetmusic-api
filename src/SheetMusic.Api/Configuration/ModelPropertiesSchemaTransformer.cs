using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SheetMusic.Api.Versioning;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Applies <see cref="AddedInApiVersionAttribute"/> and <see cref="DocumentedAsRequiredAttribute"/> to the model
/// schemas of the document for <paramref name="majorVersion"/>.
/// </summary>
public class ModelPropertiesSchemaTransformer(int majorVersion) : IOpenApiSchemaTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (schema.Properties is null)
            return Task.CompletedTask;

        foreach (var property in context.JsonTypeInfo.Properties)
        {
            var attributes = property.AttributeProvider?.GetCustomAttributes(inherit: true) ?? [];

            if (attributes.OfType<AddedInApiVersionAttribute>().Any(a => a.MajorVersion > majorVersion))
                schema.Properties.Remove(property.Name);

            if (attributes.OfType<DocumentedAsRequiredAttribute>().Any() && schema.Properties.TryGetValue(property.Name, out var propertySchema))
            {
                schema.Required ??= new HashSet<string>();
                schema.Required.Add(property.Name);

                if (propertySchema is OpenApiSchema inlineSchema)
                    inlineSchema.Type &= ~JsonSchemaType.Null;
            }
        }

        return Task.CompletedTask;
    }
}
