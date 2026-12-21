using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Users.Authorization;

/// <summary>
/// One role the current user holds in a tenant. <see cref="BandId"/> = null means the role applies to the
/// whole organization.
/// </summary>
public sealed record TenantMembership(Guid OrganizationId, Guid? BandId, string Role)
{
    public bool IsOrganizationWide => BandId is null;
}

/// <summary>
/// The tenants (organizations and bands) the current request's user can reach, resolved once per request by
/// <see cref="AuthResolver"/>. Anonymous requests, and requests whose user could not be resolved, get an empty
/// context that reaches no tenant data. Inactive organizations and bands, and every band of an inactive
/// organization, are never reachable.
/// </summary>
public interface ITenantContext
{
    /// <summary>The authenticated user's id, or <c>null</c> for an anonymous request.</summary>
    Guid? UserId { get; }

    bool IsAuthenticated { get; }

    IReadOnlyList<TenantMembership> Memberships { get; }

    /// <summary>Organizations in which the user holds at least one membership.</summary>
    IReadOnlySet<Guid> OrganizationIds { get; }

    /// <summary>
    /// Bands the user is a member of, plus every band in an organization where the user holds an
    /// organization-wide role in <see cref="TenantContext.OrganizationRolesReachingAllBands"/>.
    /// </summary>
    IReadOnlySet<Guid> BandIds { get; }

    /// <summary>Whether the user holds <paramref name="role"/> organization-wide in the organization.</summary>
    bool HasOrgRole(Guid organizationId, string role);

    /// <summary>
    /// Whether the user holds <paramref name="role"/> in the band directly, or holds any organization-wide role in
    /// <see cref="TenantContext.OrganizationRolesReachingAllBands"/> in the band's organization (an organization
    /// Noteansvarlig/Admin satisfies every band role check in that organization).
    /// </summary>
    bool HasBandRole(Guid bandId, string role);

    /// <summary>
    /// Resolves the organization of a band in one of the user's organizations. Returns <c>false</c> for bands
    /// outside the user's organizations (or inactive ones), which the user therefore cannot reach.
    /// </summary>
    bool TryGetBandOrganizationId(Guid bandId, out Guid organizationId);
}

/// <summary>Scoped <see cref="ITenantContext"/>, filled by <see cref="AuthResolver"/> during authentication.</summary>
public sealed class TenantContext : ITenantContext
{
    /// <summary>Organization-wide roles that also apply to every band in the organization.</summary>
    public static readonly IReadOnlySet<string> OrganizationRolesReachingAllBands =
        new HashSet<string>([Roles.Noteansvarlig, Roles.Admin], StringComparer.OrdinalIgnoreCase);

    private IReadOnlyDictionary<Guid, Guid> bandOrganizationIds = new Dictionary<Guid, Guid>();

    public Guid? UserId { get; private set; }
    public bool IsAuthenticated => UserId is not null;
    public IReadOnlyList<TenantMembership> Memberships { get; private set; } = [];
    public IReadOnlySet<Guid> OrganizationIds { get; private set; } = new HashSet<Guid>();
    public IReadOnlySet<Guid> BandIds { get; private set; } = new HashSet<Guid>();

    private bool initialized;

    /// <summary>
    /// Fills the context for <paramref name="userId"/> with <paramref name="memberships"/>. Only
    /// <see cref="AuthResolver"/> may call this, once per request.
    /// </summary>
    /// <param name="userId">The authenticated user.</param>
    /// <param name="memberships">The user's memberships.</param>
    /// <param name="bandOrganizationIds">
    /// Band id → organization id for the bands of the organizations the user is a member of, used to let
    /// organization-wide roles reach the organization's bands.
    /// </param>
    /// <exception cref="InvalidOperationException">The context has already been initialized for this request.</exception>
    internal void Initialize(Guid userId, IEnumerable<TenantMembership> memberships, IReadOnlyDictionary<Guid, Guid> bandOrganizationIds)
    {
        if (initialized)
            throw new InvalidOperationException($"{nameof(TenantContext)} has already been initialized for this request.");

        initialized = true;

        var membershipList = memberships.ToList();

        var bandReachingOrganizationIds = membershipList
            .Where(m => m.IsOrganizationWide && OrganizationRolesReachingAllBands.Contains(m.Role))
            .Select(m => m.OrganizationId)
            .ToHashSet();

        UserId = userId;
        Memberships = membershipList;
        this.bandOrganizationIds = bandOrganizationIds;
        OrganizationIds = membershipList.Select(m => m.OrganizationId).ToHashSet();
        BandIds = membershipList
            .Where(m => m.BandId is not null)
            .Select(m => m.BandId!.Value)
            .Concat(bandOrganizationIds.Where(band => bandReachingOrganizationIds.Contains(band.Value)).Select(band => band.Key))
            .ToHashSet();
    }

    public bool HasOrgRole(Guid organizationId, string role) =>
        Memberships.Any(m => m.IsOrganizationWide && m.OrganizationId == organizationId && RoleEquals(m.Role, role));

    public bool HasBandRole(Guid bandId, string role)
    {
        if (Memberships.Any(m => m.BandId == bandId && RoleEquals(m.Role, role)))
            return true;

        // An organization-wide Noteansvarlig/Admin satisfies any band role in the organization's bands.
        return bandOrganizationIds.TryGetValue(bandId, out var organizationId)
            && Memberships.Any(m => m.IsOrganizationWide
                && m.OrganizationId == organizationId
                && OrganizationRolesReachingAllBands.Contains(m.Role));
    }

    public bool TryGetBandOrganizationId(Guid bandId, out Guid organizationId) =>
        bandOrganizationIds.TryGetValue(bandId, out organizationId);

    private static bool RoleEquals(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
