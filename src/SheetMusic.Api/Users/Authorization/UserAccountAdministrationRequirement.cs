using Microsoft.AspNetCore.Authorization;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Endpoint gate for account-level user administration (#580): organization-wide Admin in any organization, or
/// platform admin. The per-user decision is made by <see cref="UserAdministrationAccess"/>.
/// </summary>
public sealed class UserAccountAdministrationRequirement : IAuthorizationRequirement;

public sealed class UserAccountAdministrationAuthorizationHandler(ITenantContext tenant)
    : AuthorizationHandler<UserAccountAdministrationRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, UserAccountAdministrationRequirement requirement)
    {
        if (context.User.IsInRole(Roles.PlatformAdmin)
            || tenant.Memberships.Any(m => m.IsOrganizationWide && string.Equals(m.Role, Roles.Admin, StringComparison.OrdinalIgnoreCase)))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
