using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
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
using System.Security.Claims;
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
        services = BuildServices();
    }

    private ServiceProvider BuildServices(IInterceptor? interceptor = null)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddDbContext<SheetMusicContext>(options =>
        {
            options.UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null));
            if (interceptor is not null)
                options.AddInterceptors(interceptor);
        });
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole<Guid>>().AddEntityFrameworkStores<SheetMusicContext>();
        return collection.BuildServiceProvider();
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

        await GiveFirstMembershipAsync(admin.Id, admin.Id, addMember);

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

        var pause = new PauseBeforeCommand("INSERT INTO [Memberships]");
        var grant = Task.Run(() => GiveFirstMembershipAsync(other.Id, admin.Id, addMember, pause));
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

    [Fact]
    public async Task Deactivate_ShouldBlockNewMembershipsOfTheTarget_UntilItHasCommitted()
    {
        var other = NewOrganization("other");
        var target = NewUser();
        var caller = TestCaller.AddAdmin(db, TenantSeed.StavangerBrassBandOrganizationId);
        target.SecurityStamp = Guid.NewGuid().ToString();
        db.AddRange(other, target, new Membership
        {
            Id = Guid.NewGuid(),
            OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
            BandId = TenantSeed.SbbBandId,
            UserId = target.Id,
            Role = Roles.Musikant
        });
        await db.SaveChangesAsync();

        var pause = new PauseBeforeCommand("UPDATE [AspNetUsers]");
        await using var paused = BuildServices(pause);
        using var scope = paused.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        using var authorization = BuildAccess(context, caller.Id, [TenantSeed.StavangerBrassBandOrganizationId], out var access);
        IRequestHandler<DeactivateUser> handler = new DeactivateUser.Handler(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), context, access,
            TestAudit.UserAccounts(scope.ServiceProvider, context, access));
        var deactivation = Task.Run(() => handler.Handle(new DeactivateUser(target.Id, TestCaller.Principal(caller.Id)), CancellationToken.None));
        await Task.WhenAny(pause.Reached, deactivation).WaitAsync(TimeSpan.FromSeconds(30));
        if (deactivation.IsCompleted)
            await deactivation;
        pause.Reached.IsCompleted.Should().BeTrue("the account update should have been intercepted");

        // The caller's access is checked but the account not yet written: the membership has to wait.
        await using var concurrent = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString()).Options);
        concurrent.Add(new Membership { Id = Guid.NewGuid(), OrganizationId = other.Id, UserId = target.Id, Role = Roles.Musikant });
        var insert = Task.Run(() => concurrent.SaveChangesAsync());
        await Task.WhenAny(insert, Task.Delay(TimeSpan.FromSeconds(3)));
        var insertedBeforeCommit = insert.IsCompleted;
        pause.Release();
        await Task.WhenAll(deactivation, insert);

        insertedBeforeCommit.Should().BeFalse();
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

    private async Task GiveFirstMembershipAsync(Guid callerId, Guid userId, bool addMember, IInterceptor? interceptor = null)
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null));
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        await using var context = new SheetMusicContext(options.Options);
        var tenant = TestTenant.ForUser(callerId, TenantSeed.StavangerBrassBandOrganizationId);

        if (addMember)
        {
            using var scope = services.CreateScope();
            IRequestHandler<AddMember> handler = new AddMember.Handler(context,
                scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(), tenant, TestAuditLog.For(context));

            await handler.Handle(new AddMember(null, userId, TenantSeed.StavangerBrassBandOrganizationId, TenantSeed.SbbBandId), CancellationToken.None);
        }
        else
        {
            IRequestHandler<AssignRole> handler = new AssignRole.Handler(context, tenant, TestAuditLog.For(context));

            await handler.Handle(new AssignRole(userId, Roles.Arkivleser, TenantSeed.StavangerBrassBandOrganizationId, null), CancellationToken.None);
        }
    }

    /// <summary>Holds the first command containing <paramref name="sql"/> until released.</summary>
    private sealed class PauseBeforeCommand(string sql) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => reached.Task;

        public void Release() => released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(sql) && reached.TrySetResult())
                await released.Task;

            return result;
        }
    }

    /// <summary>The Admin being removed is also the caller.</summary>
    private async Task RemoveAdminAsync(Guid userId, Guid organizationId)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        IRequestHandler<RemoveRole> handler = new RemoveRole.Handler(context, TestTenant.ForUser(userId, organizationId),
            TestAuditLog.For(context));

        await handler.Handle(new RemoveRole(userId, Roles.Admin, organizationId, null), CancellationToken.None);
    }

    private async Task HardDeleteAsync(Guid userId)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        // Self-delete by an Admin everywhere the target is, so the account-action check passes and the last-Admin guard decides.
        var organizationIds = await context.Memberships.Where(m => m.UserId == userId).Select(m => m.OrganizationId).ToListAsync();
        using var authorization = BuildAccess(context, userId, [TenantSeed.StavangerBrassBandOrganizationId, .. organizationIds], out var access);
        IRequestHandler<DeleteUser> handler = new DeleteUser.Handler(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            context,
            access,
            blobClient.Object,
            NullLogger<DeleteUser.Handler>.Instance,
            TestAudit.UserAccounts(scope.ServiceProvider, context, access));

        await handler.Handle(new DeleteUser(userId, TestCaller.Principal(userId), hardDelete: true), CancellationToken.None);
    }

    private static ServiceProvider BuildAccess(SheetMusicContext context, Guid callerId, Guid[] adminOrganizationIds, out UserAdministrationAccess access)
    {
        var tenant = TestTenant.ForUser(callerId, [.. adminOrganizationIds.Distinct()]);
        var provider = new ServiceCollection()
            .AddLogging()
            .AddAuthorizationCore()
            .AddSingleton<IAuthorizationHandler>(new OrganizationRoleAuthorizationHandler(tenant))
            .BuildServiceProvider();
        access = new UserAdministrationAccess(context, tenant, provider.GetRequiredService<IAuthorizationService>());
        return provider;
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
