using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Audit;

/// <summary>
/// The platform endpoints, those with <c>[Authorize(Roles = Roles.PlatformAdmin)]</c>, and the action names of their
/// refused requests. A refusal there is a platform-level event, whatever organization the request names.
/// </summary>
internal static class PlatformEndpoints
{
    public static bool RequiresPlatformAdmin(IEnumerable<object>? endpointMetadata) =>
        endpointMetadata?.OfType<IAuthorizeData>().Any(data => data.Roles == Roles.PlatformAdmin) == true;

    /// <summary>The action of the generic event recorded for a 403 from the endpoint.</summary>
    public static string RefusalAction(ControllerActionDescriptor? descriptor)
    {
        var action = descriptor is null
            ? "endpoint.unknown"
            : $"endpoint.{descriptor.ControllerName}.{descriptor.ActionName}".ToLowerInvariant();

        return action.Length <= AuditEvent.ActionMaxLength ? action : action[..AuditEvent.ActionMaxLength];
    }

    /// <summary>
    /// The refusal actions that only platform endpoints record. A name shared with another endpoint (e.g. in another
    /// API version) is left out, since its events may concern an organization.
    /// </summary>
    public static string[] RefusalActions(IActionDescriptorCollectionProvider actions) =>
    [
        .. actions.ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>()
            .GroupBy(RefusalAction)
            .Where(group => group.All(descriptor => RequiresPlatformAdmin(descriptor.EndpointMetadata)))
            .Select(group => group.Key)
    ];
}
