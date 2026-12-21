using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Users;

/// <summary>
/// Runs <see cref="AuthResolver"/> against a real SQL Server (#497): the in-memory provider can't prove the
/// projection translates, nor that user, roles, memberships and bands arrive in a single round-trip.
/// </summary>
[Collection(Collections.SqlServer)]
public class AuthResolverSqlServerTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext setupDb = sqlServer.CreateContextForNewDatabase();

    public async Task InitializeAsync() => await setupDb.Database.MigrateAsync();

    public async Task DisposeAsync()
    {
        await setupDb.Database.EnsureDeletedAsync();
        await setupDb.DisposeAsync();
    }

    [Fact]
    public async Task ResolveAsync_ShouldLoadUserRolesMembershipsAndBandsInOneCommand()
    {
        var userId = await InsertUserAsync(Roles.Noteansvarlig);
        setupDb.Memberships.Add(new Membership
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
            BandId = null,
            Role = Roles.Noteansvarlig
        });
        await setupDb.SaveChangesAsync();

        var commands = new CommandCounter();
        await using var db = CreateContext(commands);
        var tenant = new TenantContext();

        var resolved = await new AuthResolver(db, tenant, NullLogger<AuthResolver>.Instance).ResolveAsync(userId);

        commands.Count.Should().Be(1);
        resolved!.Roles.Should().BeEquivalentTo([Roles.Noteansvarlig]);
        tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId, TenantSeed.SbbUngBandId]);
        tenant.HasBandRole(TenantSeed.SbbUngBandId, Roles.Noteansvarlig).Should().BeTrue();
    }

    [Fact]
    public async Task ResolveAsync_ShouldDeriveMembershipsFromRoles_WhenUserHasNoMembershipRows()
    {
        var userId = await InsertUserAsync(Roles.Musikant);

        await using var db = CreateContext(new CommandCounter());
        var tenant = new TenantContext();

        await new AuthResolver(db, tenant, NullLogger<AuthResolver>.Instance).ResolveAsync(userId);

        tenant.Memberships.Should().BeEquivalentTo([new TenantMembership(TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId, Roles.Musikant)]);
        tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId]);
        tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeTrue();
    }

    [Fact]
    public async Task ResolveAsync_ShouldSkipInactiveBandsInOneCommand()
    {
        var userId = await InsertUserAsync(Roles.Admin);
        setupDb.Memberships.AddRange(
            new Membership { Id = Guid.NewGuid(), UserId = userId, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, BandId = null, Role = Roles.Admin },
            new Membership { Id = Guid.NewGuid(), UserId = userId, OrganizationId = TenantSeed.StavangerBrassBandOrganizationId, BandId = TenantSeed.SbbUngBandId, Role = Roles.Musikant });
        (await setupDb.Bands.SingleAsync(b => b.Id == TenantSeed.SbbUngBandId)).Inactive = true;
        await setupDb.SaveChangesAsync();

        var commands = new CommandCounter();
        await using var db = CreateContext(commands);
        var tenant = new TenantContext();

        await new AuthResolver(db, tenant, NullLogger<AuthResolver>.Instance).ResolveAsync(userId);

        commands.Count.Should().Be(1);
        tenant.Memberships.Should().BeEquivalentTo([new TenantMembership(TenantSeed.StavangerBrassBandOrganizationId, null, Roles.Admin)]);
        tenant.BandIds.Should().BeEquivalentTo([TenantSeed.SbbBandId]);
        tenant.HasBandRole(TenantSeed.SbbBandId, Roles.Musikant).Should().BeTrue();
    }

    private SheetMusicContext CreateContext(CommandCounter counter) => new(
        new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(setupDb.Database.GetConnectionString())
            .AddInterceptors(counter)
            .Options);

    private async Task<Guid> InsertUserAsync(string roleName)
    {
        var role = await setupDb.Roles.SingleOrDefaultAsync(r => r.Name == roleName);
        if (role is null)
        {
            role = new IdentityRole<Guid> { Id = Guid.NewGuid(), Name = roleName, NormalizedName = roleName.ToUpperInvariant() };
            setupDb.Roles.Add(role);
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = $"{Guid.NewGuid():N}@user.com",
            NormalizedUserName = $"{Guid.NewGuid():N}@USER.COM",
            Inactive = false
        };
        setupDb.Users.Add(user);
        setupDb.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = role.Id });
        await setupDb.SaveChangesAsync();

        return user.Id;
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
