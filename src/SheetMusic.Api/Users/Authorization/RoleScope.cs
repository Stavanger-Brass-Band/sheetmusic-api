using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// The level a role is assigned at (#507): band roles apply to one band, organization roles to a whole organization.
/// </summary>
public static class RoleScope
{
    public static readonly IReadOnlySet<string> BandRoles = new HashSet<string>([Roles.Musikant, Roles.Prosjektleder], StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlySet<string> OrganizationRoles = new HashSet<string>([Roles.Arkivleser, Roles.Noteansvarlig, Roles.Admin], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether exactly the scope matching <paramref name="roleName"/>'s level is given: a band for band roles,
    /// an organization for organization roles. Unknown roles are never valid.
    /// </summary>
    public static bool IsValid(string? roleName, Guid? bandId, Guid? organizationId)
    {
        if (roleName is null)
            return false;
        if (BandRoles.Contains(roleName))
            return bandId is { } band && band != Guid.Empty && organizationId is null;
        if (OrganizationRoles.Contains(roleName))
            return organizationId is { } organization && organization != Guid.Empty && bandId is null;
        return false;
    }

    /// <summary>The canonical casing of a known role name, as stored in <c>Memberships.Role</c>.</summary>
    public static string Canonical(string roleName) =>
        Roles.All.First(role => string.Equals(role, roleName, StringComparison.OrdinalIgnoreCase));

    public static string Describe(string? roleName) => roleName is not null && BandRoles.Contains(roleName)
        ? $"'{roleName}' is a band role: give bandId and omit organizationId."
        : $"'{roleName}' is an organization role: give organizationId and omit bandId.";
}
