using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using System;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// The last-Admin guard (#602) on SQL Server: the serializable transaction under concurrency, rollback, tenant
/// filters and the legacy Admin queries.
/// </summary>
[Collection(Collections.SqlServer)]
public class LastAdminTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly Mock<IBlobClient> blobClient = new(MockBehavior.Strict);
    private ServiceProvider services = null!;

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();

        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddDbContext<SheetMusicContext>(options => options.UseSqlServer(db.Database.GetConnectionString(),
            sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<SheetMusicContext>();
        services = collection.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentRemovals_ShouldLeaveOneAdmin()
    {
        for (var round = 0; round < 8; round++)
        {
            var organization = NewOrganization($"concurrent-{round}");
            var first = NewUser();
            var second = NewUser();
            db.AddRange(organization, first, second, AdminOf(organization, first), AdminOf(organization, second),
                new Band { Id = Guid.NewGuid(), OrganizationId = organization.Id, Name = "Band", ShortName = "B" });
            await db.SaveChangesAsync();

            // All mixes of RemoveRole and hard delete.
            Func<Task> Removal(ApplicationUser user, bool hardDelete) =>
                hardDelete ? () => HardDeleteAsync(user.Id) : () => RemoveAdminAsync(user.Id, organization.Id);
            var results = await Task.WhenAll(new[] { Removal(first, (round & 1) != 0), Removal(second, (round & 2) != 0) }
                .Select(removal => Task.Run(() => Record.ExceptionAsync(removal))));

            results.Count(error => error is null).Should().Be(1, string.Join(Environment.NewLine, results.Select(error => error?.ToString())));
            results.Where(error => error is not null).Should().AllBeOfType<LastOrganizationAdminError>();
            (await db.Memberships.CountAsync(m => m.OrganizationId == organization.Id)).Should().Be(1);
        }
    }

    [Fact]
    public async Task HardDelete_ShouldChangeNothing_WhenAnyOfTheAdministeredOrganizationsHasContent()
    {
        var empty = NewOrganization("empty");
        var archive = NewOrganization("archive");
        var admin = NewUser();
        admin.ProfilePictureBlobName = "picture";
        db.AddRange(empty, archive, admin, AdminOf(empty, admin), AdminOf(archive, admin),
            new SheetMusicSet(1, "Hidden by the tenant filter") { OrganizationId = archive.Id });
        await db.SaveChangesAsync();

        var delete = () => HardDeleteAsync(admin.Id);

        await delete.Should().ThrowAsync<LastOrganizationAdminError>();
        (await db.Users.AnyAsync(u => u.Id == admin.Id)).Should().BeTrue();
        (await db.Memberships.CountAsync(m => m.UserId == admin.Id)).Should().Be(2);
        blobClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task LegacyOnlyAdmin_ShouldNotBeRemovedOrHardDeleted()
    {
        var admin = NewUser();
        var roleId = Guid.NewGuid();
        db.AddRange(admin,
            new IdentityRole<Guid> { Id = roleId, Name = Roles.Admin, NormalizedName = Roles.Admin.ToUpperInvariant() },
            new IdentityUserRole<Guid> { UserId = admin.Id, RoleId = roleId });
        await db.SaveChangesAsync();

        var remove = () => RemoveAdminAsync(admin.Id, TenantSeed.StavangerBrassBandOrganizationId);
        var delete = () => HardDeleteAsync(admin.Id);

        await remove.Should().ThrowAsync<LastOrganizationAdminError>();
        await delete.Should().ThrowAsync<LastOrganizationAdminError>();
        (await db.UserRoles.AnyAsync(userRole => userRole.UserId == admin.Id)).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyOnlyAdmin_ShouldStayAdmin_WhenGivenTheirFirstMembership(bool addMember)
    {
        var admin = await CreateLegacyAdminAsync();

        await GiveFirstMembershipAsync(admin.Id, addMember);

        (await IsSbbAdminAsync(admin.Id)).Should().BeTrue();
        (await db.Memberships.CountAsync(m => m.UserId == admin.Id)).Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRemoval_ShouldNotBeUndone_ByMaterializingTheLegacyRole(bool addMember)
    {
        var admin = await CreateLegacyAdminAsync();
        var other = NewUser();
        db.AddRange(other, new Membership
        {
            Id = Guid.NewGuid(),
            OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
            UserId = other.Id,
            Role = Roles.Admin
        });
        await db.SaveChangesAsync();

        var pause = new PauseBeforeMembershipInsert();
        var grant = Task.Run(() => GiveFirstMembershipAsync(admin.Id, addMember, pause));
        await pause.Reached.WaitAsync(TimeSpan.FromSeconds(30));

        // The legacy role is read but not yet written. Unprotected, the removal commits now and is then undone;
        // in a serializable transaction it has to wait.
        var removal = Task.Run(() => RemoveAdminAsync(admin.Id, TenantSeed.StavangerBrassBandOrganizationId));
        await Task.WhenAny(removal, Task.Delay(TimeSpan.FromSeconds(3)));
        pause.Release();
        await Task.WhenAll(grant, removal);

        (await IsSbbAdminAsync(admin.Id)).Should().BeFalse();
        (await db.UserRoles.AnyAsync(userRole => userRole.UserId == admin.Id)).Should().BeFalse();
    }

    private async Task<ApplicationUser> CreateLegacyAdminAsync()
    {
        var admin = NewUser();
        var roleId = Guid.NewGuid();
        db.AddRange(admin,
            new IdentityRole<Guid> { Id = roleId, Name = Roles.Admin, NormalizedName = Roles.Admin.ToUpperInvariant() },
            new IdentityUserRole<Guid> { UserId = admin.Id, RoleId = roleId });
        await db.SaveChangesAsync();
        return admin;
    }

    private Task<bool> IsSbbAdminAsync(Guid userId) => db.Memberships.AnyAsync(m => m.UserId == userId
        && m.OrganizationId == TenantSeed.StavangerBrassBandOrganizationId && m.BandId == null && m.Role == Roles.Admin);

    private async Task GiveFirstMembershipAsync(Guid userId, bool addMember, IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null));
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        await using var context = new SheetMusicContext(options.Options);

        if (addMember)
        {
            using var scope = services.CreateScope();
            IRequestHandler<AddMember> handler = new AddMember.Handler(context,
                scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());

            await handler.Handle(new AddMember(null, userId, TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId), CancellationToken.None);
        }
        else
        {
            IRequestHandler<AssignRole> handler = new AssignRole.Handler(context);

            await handler.Handle(new AssignRole(userId, Roles.Arkivleser, TenantSeed.StavangerBrassBandOrganizationId, null), CancellationToken.None);
        }
    }

    /// <summary>Holds the first <c>Memberships</c> insert until released.</summary>
    private sealed class PauseBeforeMembershipInsert : DbCommandInterceptor
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => reached.Task;

        public void Release() => released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO [Memberships]") && reached.TrySetResult())
                await released.Task;

            return result;
        }
    }

    private async Task RemoveAdminAsync(Guid userId, Guid organizationId)
    {
        using var scope = services.CreateScope();
        IRequestHandler<RemoveRole> handler = new RemoveRole.Handler(scope.ServiceProvider.GetRequiredService<SheetMusicContext>());

        await handler.Handle(new RemoveRole(userId, Roles.Admin, organizationId, null), CancellationToken.None);
    }

    private async Task HardDeleteAsync(Guid userId)
    {
        using var scope = services.CreateScope();
        IRequestHandler<DeleteUser> handler = new DeleteUser.Handler(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            scope.ServiceProvider.GetRequiredService<SheetMusicContext>(),
            blobClient.Object,
            NullLogger<DeleteUser.Handler>.Instance);

        await handler.Handle(new DeleteUser(userId, hardDelete: true), CancellationToken.None);
    }

    private static Organization NewOrganization(string slug) => new() { Id = Guid.NewGuid(), Name = slug, ShortName = "O", Slug = slug };

    private static Membership AdminOf(Organization organization, ApplicationUser user) =>
        new() { Id = Guid.NewGuid(), OrganizationId = organization.Id, UserId = user.Id, Role = Roles.Admin };

    private static ApplicationUser NewUser()
    {
        var id = Guid.NewGuid();
        return new ApplicationUser { Id = id, UserName = $"{id:N}@user.com", Email = $"{id:N}@user.com", DisplayName = "Admin", Inactive = false };
    }
}
