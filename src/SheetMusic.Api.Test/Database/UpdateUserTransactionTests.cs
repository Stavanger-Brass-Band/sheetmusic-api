using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.RequestModels;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// Updating another user on SQL Server (#663): the authorization check, the profile update and the password reset
/// share one serializable transaction.
/// </summary>
[Collection(Collections.SqlServer)]
public class UpdateUserTransactionTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string OriginalPassword = "Original123!";
    private const string NewPassword = "Changed123!";

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private Guid callerId;
    private readonly Organization otherOrganization = new() { Id = Guid.NewGuid(), Name = "Other", ShortName = "O", Slug = "other" };
    private readonly ApplicationUser target = new()
    {
        Id = Guid.NewGuid(),
        UserName = "target@user.com",
        NormalizedUserName = "TARGET@USER.COM",
        Email = "target@user.com",
        NormalizedEmail = "TARGET@USER.COM",
        DisplayName = "Original",
        SecurityStamp = Guid.NewGuid().ToString()
    };

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();
        callerId = TestCaller.AddAdmin(db, TenantSeed.StavangerBrassBandOrganizationId).Id;

        target.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(target, OriginalPassword);
        db.AddRange(otherOrganization, target, new Membership
        {
            Id = Guid.NewGuid(),
            OrganizationId = TenantSeed.StavangerBrassBandOrganizationId,
            BandId = TenantSeed.SbbBandId,
            UserId = target.Id,
            Role = Roles.Musikant
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task UpdateUser_ShouldBlockNewMembershipsOfTheTarget_UntilItHasCommitted()
    {
        var pause = new PauseBeforeUserUpdate();
        var update = Task.Run(() => UpdateAsync(new UpdateUserRequest { Password = NewPassword }, pause));
        await Task.WhenAny(pause.Reached, update).WaitAsync(TimeSpan.FromSeconds(30));
        if (update.IsCompleted)
            await update;
        pause.Reached.IsCompleted.Should().BeTrue("the account update should have been intercepted");

        // The caller's access is checked but the account not yet written: the membership has to wait.
        var insert = Task.Run(JoinOtherOrganizationAsync);
        await Task.WhenAny(insert, Task.Delay(TimeSpan.FromSeconds(3)));
        var insertedBeforeCommit = insert.IsCompleted;
        pause.Release();
        await Task.WhenAll(update, insert);

        insertedBeforeCommit.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateUser_ShouldChangeNothing_WhenThePasswordIsRejected()
    {
        var update = () => UpdateAsync(new UpdateUserRequest { Name = "Changed", Email = "changed@user.com", Password = "weak" });

        await update.Should().ThrowAsync<PasswordRequirementsNotMetError>();
        await AssertAccountAsync("Original", "target@user.com", OriginalPassword);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateUser_ShouldStartOver_WhenTheTransactionIsRetried(bool targetJoinsAnotherOrganization)
    {
        // The profile is saved and the password write fails transiently, like a deadlock with a new membership.
        var failure = new FailSecondUserUpdate(targetJoinsAnotherOrganization ? JoinOtherOrganizationAsync : null);

        var error = await Record.ExceptionAsync(() => UpdateAsync(
            new UpdateUserRequest { Name = "Changed", Email = "changed@user.com", Password = NewPassword }, failure));

        failure.Failed.Should().BeTrue();
        if (targetJoinsAnotherOrganization)
        {
            error.Should().BeOfType<UserUpdateForbiddenError>();
            await AssertAccountAsync("Original", "target@user.com", OriginalPassword);
        }
        else
        {
            error.Should().BeNull();
            await AssertAccountAsync("Changed", "changed@user.com", NewPassword);
            (await AuditedActionsAsync()).Should().BeEquivalentTo("user.name.changed", "user.email.changed", "user.password.changed");
        }
    }

    [Fact]
    public async Task UpdateUser_ShouldRecordEachChangeOnce_WhenTheCommitSucceedsButIsReportedAsFailed()
    {
        var failure = new FailAfterCommitOnce();

        await UpdateAsync(new UpdateUserRequest { Name = "Changed", Password = NewPassword }, failure);

        failure.Failed.Should().BeTrue();
        (await AuditedActionsAsync()).Should().BeEquivalentTo("user.name.changed", "user.password.changed");
    }

    private Task<List<string>> AuditedActionsAsync() => db.AuditEvents.IgnoreQueryFilters().Select(e => e.Action).ToListAsync();

    private async Task UpdateAsync(UpdateUserRequest request, IInterceptor? interceptor = null)
    {
        var tenant = TestTenant.ForUser(callerId, TenantSeed.StavangerBrassBandOrganizationId);
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddDataProtection();
        collection.AddAuthorizationCore();
        collection.AddSingleton<IAuthorizationHandler>(new OrganizationRoleAuthorizationHandler(tenant));
        collection.AddDbContext<SheetMusicContext>(options =>
        {
            options.UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null));
            if (interceptor is not null)
                options.AddInterceptors(interceptor);
        });
        collection.AddIdentityCore<ApplicationUser>(options => options.User.RequireUniqueEmail = true)
            .AddEntityFrameworkStores<SheetMusicContext>()
            .AddDefaultTokenProviders();

        await using var services = collection.BuildServiceProvider();
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var access = new UserAdministrationAccess(context, tenant, scope.ServiceProvider.GetRequiredService<IAuthorizationService>());
        IRequestHandler<UpdateUser> handler = new UpdateUser.Handler(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            context,
            access,
            Options.Create(new IdentityOptions()),
            TestAudit.UserAccounts(scope.ServiceProvider, context, access));
        var caller = TestCaller.Principal(callerId);

        await handler.Handle(new UpdateUser(target.Id, caller, request), CancellationToken.None);
    }

    private async Task JoinOtherOrganizationAsync()
    {
        await using var concurrent = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString()).Options);
        concurrent.Add(new Membership { Id = Guid.NewGuid(), OrganizationId = otherOrganization.Id, UserId = target.Id, Role = Roles.Musikant });
        await concurrent.SaveChangesAsync();
    }

    private async Task AssertAccountAsync(string name, string email, string password)
    {
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id);
        user.DisplayName.Should().Be(name);
        user.Email.Should().Be(email);
        user.UserName.Should().Be(email);
        new PasswordHasher<ApplicationUser>().VerifyHashedPassword(user, user.PasswordHash!, password)
            .Should().NotBe(PasswordVerificationResult.Failed);
    }

    private sealed class PauseBeforeUserUpdate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => reached.Task;

        public void Release() => released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE [AspNetUsers]") && reached.TrySetResult())
                await released.Task;

            return result;
        }
    }

    private sealed class FailAfterCommitOnce : DbTransactionInterceptor
    {
        public bool Failed { get; private set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (Failed)
                return Task.CompletedTask;

            Failed = true;
            throw new TimeoutException("Simulated lost commit acknowledgement");
        }
    }

    /// <summary>
    /// Fails the second account update once with a transient error, then runs <paramref name="beforeRetry"/> when the
    /// next attempt starts its transaction.
    /// </summary>
    private sealed class FailSecondUserUpdate(Func<Task>? beforeRetry) : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private int updates;

        public bool Failed { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE [AspNetUsers]") && ++updates == 2)
            {
                Failed = true;
                throw new TimeoutException("Simulated transient failure");
            }

            return ValueTask.FromResult(result);
        }

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (Failed && beforeRetry is not null)
                await beforeRetry();

            return result;
        }
    }
}
