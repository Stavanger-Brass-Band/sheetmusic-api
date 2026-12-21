using FluentAssertions;
using SheetMusic.Api.Users.Authorization;
using System;
using Xunit;

namespace SheetMusic.Api.Test.Users;

public class RoleMembershipMappingTests
{
    // Pinned literals, not TenantSeed or Roles: must match the CopyUserRolesToMemberships migration's hard-coded map
    // and the ids seeded by AddOrganizationBandMembership.
    private const string StavangerBrassBand = "08a9fb01-84fc-4e10-a95c-d352a9ff7a6f";
    private const string SbbBand = "fab2a057-9d8e-4cd6-9f06-f57e999d8f4b";

    [Theory]
    [InlineData("Musikant", SbbBand)]
    [InlineData("Prosjektleder", SbbBand)]
    [InlineData("Arkivleser", null)]
    [InlineData("Noteansvarlig", null)]
    [InlineData("Admin", null)]
    public void GetScope_ShouldMapRoleToSameScopeAsMigration(string roleName, string? bandId)
    {
        RoleMembershipMapping.GetScope(roleName).Should().Be(
            new RoleMembershipScope(roleName, new Guid(StavangerBrassBand), bandId is null ? null : new Guid(bandId)));
    }

    [Fact]
    public void GetScope_ShouldMapEveryAssignableRole()
    {
        foreach (var roleName in Roles.All)
            RoleMembershipMapping.GetScope(roleName).Role.Should().Be(roleName);
    }

    [Fact]
    public void GetScope_ShouldThrow_WhenRoleHasNoMapping()
    {
        var act = () => RoleMembershipMapping.GetScope("Gjest");

        act.Should().Throw<InvalidOperationException>().WithMessage("*Gjest*");
    }
}
