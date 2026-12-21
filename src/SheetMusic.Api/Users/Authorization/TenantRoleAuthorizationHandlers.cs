using Microsoft.AspNetCore.Authorization;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Failure reason recorded when the resource belongs to an organization or band the user cannot reach. Callers map
/// it to 404 so resources in other tenants are never revealed by a 403.
/// </summary>
public sealed class NotInTenantFailureReason(IAuthorizationHandler handler)
    : AuthorizationFailureReason(handler, "The resource is outside the user's organizations.");

/// <summary>
/// Evaluates <see cref="TenantRoleRequirement"/> against an <see cref="OrganizationResource"/>: an organization-wide
/// role from <see cref="TenantRoleRequirement.OrganizationRoles"/> in that organization.
/// </summary>
public sealed class OrganizationRoleAuthorizationHandler(ITenantContext tenant)
    : AuthorizationHandler<TenantRoleRequirement, OrganizationResource>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantRoleRequirement requirement, OrganizationResource resource)
    {
        if (!tenant.OrganizationIds.Contains(resource.OrganizationId))
        {
            context.Fail(new NotInTenantFailureReason(this));
            return Task.CompletedTask;
        }

        if (requirement.AnyMembership || requirement.OrganizationRoles.Any(role => tenant.HasOrgRole(resource.OrganizationId, role)))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}

/// <summary>
/// Evaluates <see cref="TenantRoleRequirement"/> against a <see cref="BandResource"/>: an organization-wide role from
/// <see cref="TenantRoleRequirement.OrganizationRoles"/> in the band's organization, or a role from
/// <see cref="TenantRoleRequirement.BandRoles"/> held directly in the band. A band role held in a sibling band (e.g.
/// Prosjektleder in SBB Ung for an SBB project) does not count.
/// </summary>
public sealed class BandRoleAuthorizationHandler(ITenantContext tenant)
    : AuthorizationHandler<TenantRoleRequirement, BandResource>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantRoleRequirement requirement, BandResource resource)
    {
        if (tenant.GetBandOrganizationId(resource.BandId) is not { } organizationId)
        {
            context.Fail(new NotInTenantFailureReason(this));
            return Task.CompletedTask;
        }

        var hasOrganizationRole = requirement.OrganizationRoles.Any(role => tenant.HasOrgRole(organizationId, role));
        var hasBandRole = tenant.Memberships.Any(m => m.BandId == resource.BandId && requirement.BandRoles.Contains(m.Role));

        if (hasOrganizationRole || hasBandRole)
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}

/// <summary>
/// Endpoint gate for <c>[Authorize(AuthPolicy.X)]</c>, evaluated before the resource is known: met when the user
/// holds a qualifying role in any of their tenants. It rejects users without any management role up front (403,
/// independent of the resource, so nothing is revealed); the per-resource decision is made by the handlers above
/// once the controller has loaded the resource.
/// </summary>
public sealed class TenantRoleGateAuthorizationHandler(ITenantContext tenant)
    : AuthorizationHandler<TenantRoleRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantRoleRequirement requirement)
    {
        if (context.Resource is OrganizationResource or BandResource)
            return Task.CompletedTask;

        var qualifies = tenant.Memberships.Any(m =>
            (m.IsOrganizationWide && requirement.OrganizationRoles.Contains(m.Role))
            || (!m.IsOrganizationWide && requirement.BandRoles.Contains(m.Role)));

        if (qualifies)
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
