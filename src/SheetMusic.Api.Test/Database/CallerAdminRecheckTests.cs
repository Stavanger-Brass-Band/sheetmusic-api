using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.RequestModels;
using SheetMusic.Api.Users.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// Writes to another user's account or access re-check the caller's Admin role inside their serializable
/// transaction (#662), on SQL Server. The caller's tenant context always claims Admin, as resolved at request start.
/// </summary>
[Collection(Collections.SqlServer)]
public class CallerAdminRecheckTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private static readonly Guid Sbb = TenantSeed.StavangerBrassBandOrganizationId;

    public enum Write
    {
        AssignRole,
        RemoveRole,
        AddMember,
        UpdateUser,
        SoftDelete,
        HardDelete,
        Deactivate,
        Activate,
        UploadPicture,
        RemovePicture
    }

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly ApplicationUser target = new()
    {
        Id = Guid.NewGuid(),
        UserName = "target@user.com",
        NormalizedUserName = "TARGET@USER.COM",
        Email = "target@user.com",
        NormalizedEmail = "TARGET@USER.COM",
        DisplayName = "Target",
        Inactive = false,
        SecurityStamp = Guid.NewGuid().ToString(),
        ProfilePictureBlobName = "profile-pictures/original.webp",
        ProfilePictureVersion = Guid.NewGuid()
    };
    private Guid callerId;

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();
        callerId = TestCaller.AddAdmin(db, Sbb).Id;
        // A second Admin, so the caller may give up the role.
        TestCaller.AddAdmin(db, Sbb);
        db.AddRange(target, new Membership
        {
            Id = Guid.NewGuid(),
            OrganizationId = Sbb,
            BandId = TenantSeed.SbbBandId,
            UserId = target.Id,
            Role = Roles.Arkivleser
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    public static TheoryData<Write> Writes => [.. Enum.GetValues<Write>()];

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Write_ShouldBeForbidden_WhenTheCallersAdminRoleIsRevokedBeforeTheTransaction(Write write)
    {
        if (write == Write.Activate)
            await db.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.Inactive, true));
        var before = await SnapshotTargetAsync();

        var run = () => RunAsync(write, new OnTransaction(starting: RevokeCallerAsync));

        (await run.Should().ThrowAsync<ExceptionBase>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SnapshotTargetAsync()).Should().Be(before);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Write_ShouldSucceed_ForAnActiveAdmin(Write write)
    {
        var before = await PrepareForChangeAsync(write);

        await RunAsync(write);

        (await SnapshotTargetAsync()).Should().NotBe(before);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Write_ShouldSucceed_ForALegacyIdentityOnlyAdmin(Write write)
    {
        await RevokeCallerAsync();
        var roleId = Guid.NewGuid();
        db.AddRange(new IdentityRole<Guid> { Id = roleId, Name = Roles.Admin, NormalizedName = Roles.Admin.ToUpperInvariant() },
            new IdentityUserRole<Guid> { UserId = callerId, RoleId = roleId });
        await db.SaveChangesAsync();
        var before = await PrepareForChangeAsync(write);

        await RunAsync(write);

        (await SnapshotTargetAsync()).Should().NotBe(before);
    }

    [Theory]
    [InlineData(Write.AssignRole)]
    [InlineData(Write.Deactivate)]
    public async Task Write_ShouldBeForbidden_WhenTheCallerIsDeactivated(Write write)
    {
        await db.Users.Where(u => u.Id == callerId).ExecuteUpdateAsync(set => set.SetProperty(u => u.Inactive, true));

        var run = () => RunAsync(write);

        (await run.Should().ThrowAsync<ExceptionBase>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Write_ShouldBeForbidden_WhenADeactivatedPlatformAdminActsOnAMemberlessUser()
    {
        await db.Memberships.Where(m => m.UserId == target.Id).ExecuteDeleteAsync();
        await db.Users.Where(u => u.Id == callerId).ExecuteUpdateAsync(set => set.SetProperty(u => u.Inactive, true));
        var before = await SnapshotTargetAsync();

        var run = () => RunAsync(Write.Deactivate, roles: Roles.PlatformAdmin);

        (await run.Should().ThrowAsync<ExceptionBase>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SnapshotTargetAsync()).Should().Be(before);
    }

    [Theory]
    [InlineData(Write.AssignRole, "INSERT INTO [Memberships]")]
    [InlineData(Write.Deactivate, "UPDATE [AspNetUsers]")]
    public async Task Revocation_ShouldWaitForTheWrite_OnceTheCallerHasBeenChecked(Write write, string sql)
    {
        var pause = new PauseBeforeCommand(sql);
        var run = Task.Run(() => RunAsync(write, pause));
        await Task.WhenAny(pause.Reached, run).WaitAsync(TimeSpan.FromSeconds(30));
        if (run.IsCompleted)
            await run;
        pause.Reached.IsCompleted.Should().BeTrue("the write should have been intercepted");

        var revocation = Task.Run(RevokeCallerAsync);
        await Task.WhenAny(revocation, Task.Delay(TimeSpan.FromSeconds(3)));
        var revokedBeforeCommit = revocation.IsCompleted;
        pause.Release();
        await Task.WhenAll(run, revocation);

        revokedBeforeCommit.Should().BeFalse();
    }

    [Theory]
    [InlineData(Write.RemoveRole)]
    [InlineData(Write.SoftDelete)]
    [InlineData(Write.Deactivate)]
    public async Task RevokingYourself_ShouldSucceed_WhenTheCommitSucceedsButIsReportedAsFailed(Write write)
    {
        var reported = false;
        var failure = new OnTransaction(committed: () =>
        {
            reported = true;
            throw new TimeoutException("Simulated lost commit acknowledgement");
        });

        await RunAsync(write, failure, onSelf: true);

        reported.Should().BeTrue();
    }

    /// <summary>Returns the target's state, after making sure the write has something to change.</summary>
    private async Task<string> PrepareForChangeAsync(Write write)
    {
        if (write == Write.Activate)
            await db.Users.Where(u => u.Id == target.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.Inactive, true));
        return await SnapshotTargetAsync();
    }

    private async Task<string> SnapshotTargetAsync()
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == target.Id);
        var memberships = await db.Memberships.Where(m => m.UserId == target.Id)
            .Select(m => $"{m.BandId}:{m.Role}")
            .ToListAsync();
        return $"{user?.DisplayName}|{user?.Inactive}|{user?.ProfilePictureBlobName}|{string.Join(",", memberships.Order())}";
    }

    private async Task RevokeCallerAsync()
    {
        await using var concurrent = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString()).Options);
        await concurrent.Memberships.Where(m => m.UserId == callerId).ExecuteDeleteAsync();
    }

    private async Task RunAsync(Write write, IInterceptor? interceptor = null,     bool onSelf = false, params string[] roles)
    {
        var tenant = TestTenant.ForUser(callerId, Sbb);
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddAuthorizationCore();
        collection.AddSingleton<IAuthorizationHandler>(new OrganizationRoleAuthorizationHandler(tenant));
        collection.AddDbContext<SheetMusicContext>(options =>
        {
            options.UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null));
            if (interceptor is not null)
                options.AddInterceptors(interceptor);
        });
        collection.AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<SheetMusicContext>();

        await using var services = collection.BuildServiceProvider();
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var access = new UserAdministrationAccess(context, tenant, scope.ServiceProvider.GetRequiredService<IAuthorizationService>());
        var caller = TestCaller.Principal(callerId, roles);
        var userId = onSelf ? callerId : target.Id;
        var blobs = new Mock<IBlobClient>().Object;
        var audit = TestAudit.UserAccounts(scope.ServiceProvider, context, access);

        switch (write)
        {
            case Write.AssignRole:
                await Send(new AssignRole.Handler(context, tenant, TestAuditLog.For(context)), new AssignRole(userId, Roles.Admin, Sbb, null));
                break;
            case Write.RemoveRole:
                var (role, bandId) = onSelf ? (Roles.Admin, (Guid?)null) : (Roles.Arkivleser, TenantSeed.SbbBandId);
                await Send(new RemoveRole.Handler(context, tenant, TestAuditLog.For(context)), new RemoveRole(userId, role, Sbb, bandId));
                break;
            case Write.AddMember:
                await Send(new AddMember.Handler(context, users, tenant, TestAuditLog.For(context)), new AddMember(null, userId, Sbb, TenantSeed.SbbBandId));
                break;
            case Write.UpdateUser:
                await Send(new UpdateUser.Handler(users, context, access, Options.Create(new IdentityOptions()), audit),
                    new UpdateUser(userId, caller, new UpdateUserRequest { Name = "Changed" }));
                break;
            case Write.SoftDelete:
            case Write.HardDelete:
                await Send(new DeleteUser.Handler(users, context, access, blobs, NullLogger<DeleteUser.Handler>.Instance, audit),
                    new DeleteUser(userId, caller, hardDelete: write == Write.HardDelete));
                break;
            case Write.Deactivate:
                await Send(new DeactivateUser.Handler(users, context, access, audit), new DeactivateUser(userId, caller));
                break;
            case Write.Activate:
                await Send(new ActivateUser.Handler(users, context, access, audit), new ActivateUser(userId, caller));
                break;
            case Write.RemovePicture:
                await Send(new RemoveProfilePicture.Handler(users, context, access, blobs, NullLogger<RemoveProfilePicture.Handler>.Instance, audit),
                    new RemoveProfilePicture(userId, caller));
                break;
            case Write.UploadPicture:
                using (var content = new MemoryStream())
                {
                    using (var image = new Image<Rgba32>(1, 1))
                        await image.SaveAsPngAsync(content);
                    content.Position = 0;
                    var upload = new UploadProfilePicture.Handler(users, context, access, blobs, new ProfilePictureProcessor(),
                        NullLogger<UploadProfilePicture.Handler>.Instance, audit);
                    await upload.Handle(new UploadProfilePicture(userId, caller, content, new ProfilePictureCropRequest { X = 0, Y = 0, Size = 1 }),
                        CancellationToken.None);
                }
                break;
        }

        static Task Send<TRequest>(IRequestHandler<TRequest> handler, TRequest request) where TRequest : IRequest =>
            handler.Handle(request, CancellationToken.None);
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

    /// <summary>Runs a callback once, when the first transaction starts or has committed.</summary>
    private sealed class OnTransaction(Func<Task>? starting = null, Func<Task>? committed = null) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (starting is { } callback)
            {
                starting = null;
                await callback();
            }

            return result;
        }

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (committed is { } callback)
            {
                committed = null;
                await callback();
            }
        }
    }
}
