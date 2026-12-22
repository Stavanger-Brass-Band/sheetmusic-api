using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Collections.Generic;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Adds the OAuth2 password flow security scheme used to sign in via <c>/token</c> to the OpenAPI document.
/// <see cref="SecurityRequirementTransformer"/> applies it to the operations that require authentication.
/// </summary>
public class OAuthSecuritySchemeTransformer : IOpenApiDocumentTransformer
{
    /// <summary>Name of the security scheme in the document's components.</summary>
    public const string SchemeName = "oauth2";

    /// <inheritdoc />
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        var securityScheme = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.OAuth2,
            Flows = new OpenApiOAuthFlows
            {
                Password = new OpenApiOAuthFlow
                {
                    TokenUrl = new Uri("/token?api-version=2.0", UriKind.Relative)
                }
            }
        };

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes.Add(SchemeName, securityScheme);

        return Task.CompletedTask;
    }
}
