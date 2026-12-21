using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Users.ViewModels;

/// <summary>
/// The roles a user holds in one organization, or in one band of that organization.
/// </summary>
public class ApiUserMembership(ApiTenantReference organization, ApiTenantReference? band, IReadOnlyList<string> roles)
{
    public ApiTenantReference Organization { get; } = organization;

    /// <summary>The band the roles apply to, or <c>null</c> when the roles apply to the whole organization.</summary>
    public ApiTenantReference? Band { get; } = band;

    public IReadOnlyList<string> Roles { get; } = roles;

    /// <summary>Groups membership rows (one per role) into one entry per organization/band.</summary>
    public static IReadOnlyList<ApiUserMembership> FromMemberships(IEnumerable<Membership> memberships) =>
        memberships
            .GroupBy(membership => (membership.OrganizationId, membership.BandId))
            .Select(group =>
            {
                var first = group.First();
                return new ApiUserMembership(
                    new ApiTenantReference(first.Organization.Id, first.Organization.Name, first.Organization.ShortName),
                    first.Band is { } band ? new ApiTenantReference(band.Id, band.Name, band.ShortName) : null,
                    group.Select(membership => membership.Role).Distinct().Order(StringComparer.Ordinal).ToList());
            })
            .OrderBy(membership => membership.Organization.Name, StringComparer.Ordinal)
            .ThenBy(membership => membership.Band is not null)
            .ThenBy(membership => membership.Band?.Name, StringComparer.Ordinal)
            .ToList();
}

/// <summary>Identifies an organization or a band.</summary>
public record ApiTenantReference(Guid Id, string Name, string ShortName);
