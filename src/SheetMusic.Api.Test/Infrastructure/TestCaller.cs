using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;
using System.Security.Claims;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>Stored callers for tests of writes that re-check the caller's Admin standing in the database (#662).</summary>
public static class TestCaller
{
    /// <summary>Adds an active account that is Admin in each of the organizations. The test saves the changes.</summary>
    public static ApplicationUser AddAdmin(SheetMusicContext db, params Guid[] organizationIds)
    {
        var id = Guid.NewGuid();
        var userName = $"{id:N}@user.com";
        var caller = new ApplicationUser
        {
            Id = id,
            UserName = userName,
            NormalizedUserName = userName.ToUpperInvariant(),
            DisplayName = "Caller",
            Inactive = false,
            SecurityStamp = Guid.NewGuid().ToString()
        };
        db.Add(caller);
        db.AddRange(organizationIds.Select(organizationId =>
            new Membership { Id = Guid.NewGuid(), OrganizationId = organizationId, UserId = id, Role = Roles.Admin }));
        return caller;
    }

    public static ClaimsPrincipal Principal(Guid userId, params string[] roles) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, userId.ToString()), .. roles.Select(role => new Claim(ClaimTypes.Role, role))], "Test"));
}
