using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Test.Tenancy.CrossOrganization;

/// <summary>
/// Lists every HTTP endpoint the application maps, from the same <see cref="EndpointDataSource"/> routing uses: MVC
/// actions, minimal APIs, health checks, OpenAPI and Scalar. A new endpoint appears here without any test change.
/// </summary>
public static class EndpointInventory
{
    /// <summary>"<c>METHOD route/template</c>", e.g. <c>GET sheetmusic/sets/{setIdentifier}</c>.</summary>
    public static IReadOnlySet<string> Discover(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint =>
            {
                var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
                var template = endpoint.RoutePattern.RawText?.TrimStart('/') ?? string.Empty;
                return (methods is { Count: > 0 } ? methods : ["ANY"]).Select(method => Key(method, template));
            })
            .ToHashSet(StringComparer.Ordinal);

    public static string Key(string method, string template) => $"{method.ToUpperInvariant()} {template.TrimStart('/')}";

    /// <summary>Endpoints the application maps that have no entry in <see cref="IsolationCatalog"/>.</summary>
    public static IReadOnlyList<string> Uncovered(IEnumerable<string> discovered) =>
        discovered.Except(IsolationCatalog.EndpointKeys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>Catalog entries for endpoints that no longer exist (renamed or removed routes).</summary>
    public static IReadOnlyList<string> Stale(IEnumerable<string> discovered) =>
        IsolationCatalog.EndpointKeys.Except(discovered, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
}
