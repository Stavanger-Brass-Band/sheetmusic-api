using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using System.Linq;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// Documents the bearer token requirement on the operations that actually require it, following the same rules as
/// the authorization middleware: <c>[AllowAnonymous]</c> wins, then <c>[Authorize]</c>, then the fallback policy.
/// </summary>
public class SecurityRequirementTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;

        if (metadata.OfType<IAllowAnonymous>().Any())
            return;

        if (!metadata.OfType<IAuthorizeData>().Any()
            && await context.ApplicationServices.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync() is null)
            return;

        operation.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(OAuthSecuritySchemeTransformer.SchemeName, context.Document)] = []
            }
        ];
    }
}
