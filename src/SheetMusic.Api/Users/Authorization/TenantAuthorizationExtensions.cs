using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Errors;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

public static class TenantAuthorizationExtensions
{
    /// <summary>
    /// Authorizes the current user for <paramref name="requirement"/> on <paramref name="resource"/> (an
    /// <see cref="OrganizationResource"/> or <see cref="BandResource"/>). Returns <c>null</c> when allowed and a
    /// <see cref="ForbidResult"/> when the user is in the resource's tenant without a qualifying role.
    /// </summary>
    /// <param name="controller">The calling controller.</param>
    /// <param name="authorizationService">The authorization service.</param>
    /// <param name="resource">The tenant resource the operation targets.</param>
    /// <param name="requirement">The required tenant role.</param>
    /// <param name="resourcePath">Path of the requested resource, used in the 404 message.</param>
    /// <exception cref="NotFoundError">
    /// The resource is outside the user's organizations; reported as 404 so other tenants' resources are never
    /// revealed by a 403.
    /// </exception>
    public static async Task<ActionResult?> AuthorizeTenantAsync(
        this ControllerBase controller,
        IAuthorizationService authorizationService,
        object resource,
        TenantRoleRequirement requirement,
        string resourcePath)
    {
        var result = await authorizationService.AuthorizeAsync(controller.User, resource, requirement);

        if (result.Succeeded)
            return null;

        if (result.Failure?.FailureReasons.OfType<NotInTenantFailureReason>().Any() == true)
            throw new NotFoundError(resourcePath);

        RefusedRequestAuditMiddleware.SetRefusedResource(controller.HttpContext, resource);
        return controller.Forbid();
    }
}
