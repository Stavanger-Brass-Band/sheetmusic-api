using FluentAssertions;
using SheetMusic.Api.Users.Authorization;
using System;
using Xunit;

namespace SheetMusic.Api.Test.Users;

public class RoleMembershipMappingTests
{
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
