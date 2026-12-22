using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit;

/// <summary>
/// Records every authenticated request answered 403, however it was refused (authorization policy,
/// <c>Forbid()</c> or a 403 error). Must run outside <c>ErrorHandlerMiddleware</c> to see the final status code.
/// A 401, and the 404 given for another organization's resources, record nothing.
/// </summary>
public class RefusedRequestAuditMiddleware(RequestDelegate next, ILogger<RefusedRequestAuditMiddleware> logger)
{
    private static readonly object ResourceKey = new();

    /// <summary>Remembers the tenant resource a 403 was about, so the event reaches that organization.</summary>
    public static void SetRefusedResource(HttpContext context, object resource) => context.Items[ResourceKey] = resource;

    public async Task InvokeAsync(HttpContext context)
    {
        await next(context);

        if (context.Response.StatusCode != StatusCodes.Status403Forbidden
            || context.User.Identity?.IsAuthenticated != true
            || AuditLog.HasRecordedRefusal(context))
            return;

        try
        {
            var auditLog = context.RequestServices.GetRequiredService<AuditLog>();
            await auditLog.RecordRefusedAsync(CreateEntry(context));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to record a refused request");
        }
    }

    private static AuditEntry CreateEntry(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        var descriptor = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>();
        var action = descriptor is null
            ? "endpoint.unknown"
            : $"endpoint.{descriptor.ControllerName}.{descriptor.ActionName}".ToLowerInvariant();

        // Only guids: other route values can be titles, slugs or e-mail addresses.
        var routeIds = new List<(string Name, Guid Id)>();
        foreach (var parameter in (endpoint as RouteEndpoint)?.RoutePattern.Parameters ?? [])
        {
            if (Guid.TryParse(context.Request.RouteValues[parameter.Name]?.ToString(), out var id))
                routeIds.Add((parameter.Name, id));
        }

        var (organizationId, bandId) = ResolveTenant(context, routeIds);
        var joinedIds = string.Join(';', routeIds.Select(route => $"{route.Name}={route.Id}"));

        return new AuditEntry(Truncate(action, AuditEvent.ActionMaxLength), "endpoint")
        {
            TargetId = routeIds.Count > 0 ? routeIds[^1].Id : null,
            OrganizationId = organizationId,
            BandId = bandId,
            ReasonCode = "forbidden",
            RouteIds = joinedIds.Length > 0 ? Truncate(joinedIds, AuditEvent.RouteIdsMaxLength) : null
        };
    }

    // Only ever an organization the caller belongs to: ids in the URL are the caller's input, and must not put an
    // event in another organization's log.
    private static (Guid? OrganizationId, Guid? BandId) ResolveTenant(HttpContext context, List<(string Name, Guid Id)> routeIds)
    {
        var tenant = context.RequestServices.GetRequiredService<ITenantContext>();
        context.Items.TryGetValue(ResourceKey, out var resource);

        var bandId = resource is BandResource band ? band.BandId : RouteId("bandId");
        if (bandId is { } id && tenant.GetBandOrganizationId(id) is { } bandOrganizationId)
            return (bandOrganizationId, id);

        var organizationId = resource is OrganizationResource organization ? organization.OrganizationId : RouteId("organizationId");
        if (organizationId is { } requested && tenant.OrganizationIds.Contains(requested))
            return (requested, null);

        return (tenant.OrganizationIds.Count == 1 ? tenant.OrganizationIds.Single() : null, null);

        Guid? RouteId(string name) =>
            routeIds.Where(route => string.Equals(route.Name, name, StringComparison.OrdinalIgnoreCase))
                .Select(route => (Guid?)route.Id)
                .FirstOrDefault();
    }

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];
}
