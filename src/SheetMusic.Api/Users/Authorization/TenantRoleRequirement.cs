using Microsoft.AspNetCore.Authorization;
using System;
using System.Collections.Generic;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// Requires the user to hold one of <see cref="OrganizationRoles"/> organization-wide in the resource's organization,
/// or (for band resources) one of <see cref="BandRoles"/> directly in the resource's band. Evaluated against an
/// <see cref="OrganizationResource"/> or <see cref="BandResource"/> by <see cref="OrganizationRoleAuthorizationHandler"/>
/// and <see cref="BandRoleAuthorizationHandler"/>.
/// Without such a resource (the <c>[Authorize(AuthPolicy.X)]</c> endpoint gate) the requirement is met when the user
/// holds a qualifying role in any of their tenants.
/// </summary>
public sealed class TenantRoleRequirement : IAuthorizationRequirement
{
    /// <summary>Manage sets, parts and categories: Noteansvarlig or Admin in the resource's organization.</summary>
    public static readonly TenantRoleRequirement ManageMusic = new(nameof(ManageMusic), [Roles.Noteansvarlig, Roles.Admin], []);

    /// <summary>
    /// Manage projects: Prosjektleder in the project's band, or Noteansvarlig/Admin in the band's organization.
    /// </summary>
    public static readonly TenantRoleRequirement ManageProjects = new(nameof(ManageProjects), [Roles.Noteansvarlig, Roles.Admin], [Roles.Prosjektleder]);

    /// <summary>Administration: Admin in the organization.</summary>
    public static readonly TenantRoleRequirement Admin = new(nameof(Admin), [Roles.Admin], []);

    /// <summary>Membership: any role in the organization, organization-wide or in one of its bands.</summary>
    public static readonly TenantRoleRequirement Member = new(nameof(Member), Roles.All, Roles.All, anyMembership: true);

    private TenantRoleRequirement(string name, IEnumerable<string> organizationRoles, IEnumerable<string> bandRoles, bool anyMembership = false)
    {
        Name = name;
        AnyMembership = anyMembership;
        OrganizationRoles = new HashSet<string>(organizationRoles, StringComparer.OrdinalIgnoreCase);
        BandRoles = new HashSet<string>(bandRoles, StringComparer.OrdinalIgnoreCase);
    }

    public string Name { get; }

    /// <summary>Met by being in the resource's tenant at all, regardless of role.</summary>
    public bool AnyMembership { get; }

    /// <summary>Roles that satisfy the requirement when held organization-wide in the resource's organization.</summary>
    public IReadOnlySet<string> OrganizationRoles { get; }

    /// <summary>Roles that satisfy the requirement when held directly in the resource's band.</summary>
    public IReadOnlySet<string> BandRoles { get; }

    public override string ToString() => $"{nameof(TenantRoleRequirement)}({Name})";
}

/// <summary>An organization-level resource: something owned by, or to be created in, the organization.</summary>
public sealed record OrganizationResource(Guid OrganizationId)
{
    /// <summary>
    /// Stavanger Brass Band, the organization every catalogue resource is created in until tenant selection exists.
    /// </summary>
    public static OrganizationResource StavangerBrassBand { get; } = new(Database.TenantSeed.StavangerBrassBandOrganizationId);
}

/// <summary>A band-level resource: something owned by, or to be created in, the band (e.g. a project).</summary>
public sealed record BandResource(Guid BandId)
{
    /// <summary>The SBB band, where every project is created until tenant selection exists.</summary>
    public static BandResource Sbb { get; } = new(Database.TenantSeed.SbbBandId);
}
