using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.Errors;
using SheetMusic.Api.Users.RequestModels;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// Password changes (#668) and deactivation (#672) revoke refresh tokens, on SQL Server: rollback and races with login
/// and rotation.
/// </summary>
[Collection(Collections.SqlServer)]
public class PasswordChangeRevocationTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string OriginalPassword = "Original123!";
    private const string NewPassword = "Changed123!";

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private Guid platformAdminId;
    private readonly ApplicationUser user = new()
    {
        Id = Guid.NewGuid(),
        UserName = "target@user.com",
        NormalizedUserName = "TARGET@USER.COM",
        Email = "target@user.com",
        NormalizedEmail = "TARGET@USER.COM",
        DisplayName = "Target",
        Inactive = false,
        SecurityStamp = Guid.NewGuid().ToString()
    };

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();
        platformAdminId = TestCaller.AddAdmin(db).Id;

        user.PasswordHash = new PasswordHasher<ApplicationUser>().HashPassword(user, OriginalPassword);
        db.Add(user);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasswordChange_ShouldChangeNothing_WhenItRollsBack(bool forgotPasswordFlow)
    {
        await LoginAsync(OriginalPassword);

        var change = () => ChangePasswordAsync(forgotPasswordFlow, new FailRevocation());

        await change.Should().ThrowAsync<Exception>();
        (await ActiveTokensAsync()).Should().Be(1);
        await LoginAsync(OriginalPassword);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasswordReset_ShouldCommitItsAuditEventWithTheNewPassword(bool rollBack)
    {
        await LoginAsync(OriginalPassword);
        var reset = () => ChangePasswordAsync(forgotPasswordFlow: true, rollBack ? new FailRevocation() : null);

        if (rollBack)
            await reset.Should().ThrowAsync<Exception>();
        else
            await reset();

        (await db.AuditEvents.IgnoreQueryFilters().CountAsync(e => e.Action == AuthenticationAudit.PasswordReset))
            .Should().Be(rollBack ? 0 : 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasswordChange_ShouldRevokeRefreshTokens(bool forgotPasswordFlow)
    {
        var session = await LoginAsync(OriginalPassword);

        await ChangePasswordAsync(forgotPasswordFlow);

        (await ActiveTokensAsync()).Should().Be(0);
        await FluentActions.Awaiting(() => RefreshAsync(session)).Should().ThrowAsync<InvalidRefreshTokenError>();
        await LoginAsync(NewPassword);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RotationInFlight_ShouldBeRejected_WhenThePasswordChangesFirst(bool forgotPasswordFlow)
    {
        var session = await LoginAsync(OriginalPassword);
        var pause = new PauseBeforeSave();
        var refresh = Task.Run(() => RefreshAsync(session, pause));
        await pause.WaitUntilReachedAsync(refresh);

        await ChangePasswordAsync(forgotPasswordFlow);
        pause.Release();

        await FluentActions.Awaiting(() => refresh).Should().ThrowAsync<InvalidRefreshTokenError>();
        (await ActiveTokensAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RotationDuringThePasswordChange_ShouldNotLeaveAnActiveToken(bool forgotPasswordFlow)
    {
        var session = await LoginAsync(OriginalPassword);
        var pause = new PauseBeforeCommit();
        var change = Task.Run(() => ChangePasswordAsync(forgotPasswordFlow, pause));
        await pause.WaitUntilReachedAsync(change);

        var refresh = Task.Run(() => RefreshAsync(session));
        await Task.WhenAny(refresh, Task.Delay(TimeSpan.FromSeconds(3)));
        pause.Release();
        await change;

        await FluentActions.Awaiting(() => refresh).Should().ThrowAsync<InvalidRefreshTokenError>();
        (await ActiveTokensAsync()).Should().Be(0);
    }

    [Fact]
    public async Task LoginInFlightWithTheOldPassword_ShouldBeRejected_WhenThePasswordChangesFirst()
    {
        var pause = new PauseBeforeSave();
        var login = Task.Run(() => LoginAsync(OriginalPassword, pause));
        await pause.WaitUntilReachedAsync(login);

        await ChangePasswordAsync(forgotPasswordFlow: false);
        pause.Release();

        await FluentActions.Awaiting(() => login).Should().ThrowAsync<InvalidCredentialsError>();
        (await ActiveTokensAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Deactivation_ShouldChangeNothing_WhenItRollsBack(bool softDelete)
    {
        await LoginAsync(OriginalPassword);

        var deactivate = () => DeactivateAsync(softDelete, new FailRevocation());

        await deactivate.Should().ThrowAsync<Exception>();
        (await ActiveTokensAsync()).Should().Be(1);
        await LoginAsync(OriginalPassword);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RotationDuringDeactivation_ShouldNotLeaveAnActiveToken(bool softDelete)
    {
        var session = await LoginAsync(OriginalPassword);
        var pause = new PauseBeforeCommit();
        var deactivate = Task.Run(() => DeactivateAsync(softDelete, pause));
        await pause.WaitUntilReachedAsync(deactivate);

        var refresh = Task.Run(() => RefreshAsync(session));
        await Task.WhenAny(refresh, Task.Delay(TimeSpan.FromSeconds(3)));
        pause.Release();
        await deactivate;

        await FluentActions.Awaiting(() => refresh).Should().ThrowAsync<InvalidRefreshTokenError>();
        (await ActiveTokensAsync()).Should().Be(0);
    }

    [Fact]
    public async Task LoginInFlight_ShouldBeRejected_WhenTheUserIsDeactivatedFirst()
    {
        var pause = new PauseBeforeSave();
        var login = Task.Run(() => LoginAsync(OriginalPassword, pause));
        await pause.WaitUntilReachedAsync(login);

        await DeactivateAsync(softDelete: false);
        pause.Release();

        await FluentActions.Awaiting(() => login).Should().ThrowAsync<InvalidCredentialsError>();
        (await ActiveTokensAsync()).Should().Be(0);
    }

    private Task<int> ActiveTokensAsync() => db.RefreshTokens.CountAsync(t => t.UserId == user.Id && t.RevokedAt == null);

    /// <summary>Deactivates or soft-deletes the user as a platform admin, who may manage users without memberships.</summary>
    private Task DeactivateAsync(bool softDelete, IInterceptor? interceptor = null) => InScopeAsync(interceptor, async services =>
    {
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var context = services.GetRequiredService<SheetMusicContext>();
        var access = new UserAdministrationAccess(context, TestTenant.For(), services.GetRequiredService<IAuthorizationService>());
        var caller = TestCaller.Principal(platformAdminId, Roles.PlatformAdmin);

        if (softDelete)
        {
            IRequestHandler<DeleteUser> delete = new DeleteUser.Handler(userManager, context, access, null!,
                NullLogger<DeleteUser.Handler>.Instance, TestAudit.UserAccounts(services, context, access));
            await delete.Handle(new DeleteUser(user.Id, caller), CancellationToken.None);
        }
        else
        {
            IRequestHandler<DeactivateUser> deactivate = new DeactivateUser.Handler(userManager, context, access,
                TestAudit.UserAccounts(services, context, access));
            await deactivate.Handle(new DeactivateUser(user.Id, caller), CancellationToken.None);
        }

        return true;
    });

    /// <summary>Changes the password as the user, or through the forgot-password flow.</summary>
    private Task ChangePasswordAsync(bool forgotPasswordFlow, IInterceptor? interceptor = null) => InScopeAsync(interceptor, async services =>
    {
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var context = services.GetRequiredService<SheetMusicContext>();
        var options = Options.Create(new IdentityOptions());

        if (forgotPasswordFlow)
        {
            var token = await userManager.GeneratePasswordResetTokenAsync((await userManager.FindByIdAsync(user.Id.ToString()))!);
            IRequestHandler<ResetPassword> reset = new ResetPassword.Handler(userManager, context, options,
                services.GetRequiredService<AuditLog>());
            await reset.Handle(new ResetPassword(user.Email!, token, NewPassword), CancellationToken.None);
        }
        else
        {
            var tenant = TestTenant.For(TenantSeed.StavangerBrassBandOrganizationId);
            var access = new UserAdministrationAccess(context, tenant, services.GetRequiredService<IAuthorizationService>());
            IRequestHandler<UpdateUser> update = new UpdateUser.Handler(userManager, context, access, options,
                TestAudit.UserAccounts(services, context, access));
            var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user.Id.ToString())], "Test"));
            await update.Handle(new UpdateUser(user.Id, caller, new UpdateUserRequest { Password = NewPassword }), CancellationToken.None);
        }

        return true;
    });

    private Task<ApiAccessTokens> LoginAsync(string password, IInterceptor? interceptor = null) => InScopeAsync(interceptor, services =>
    {
        IRequestHandler<Login, ApiAccessTokens> login = new Login.Handler(services.GetRequiredService<UserManager<ApplicationUser>>(),
            services.GetRequiredService<SignInManager<ApplicationUser>>(), services.GetRequiredService<SheetMusicContext>(),
            services.GetRequiredService<IConfiguration>(), services.GetRequiredService<AuditLog>());
        return login.Handle(new Login(user.Email!, password), CancellationToken.None);
    });

    private Task<ApiAccessTokens> RefreshAsync(ApiAccessTokens session, IInterceptor? interceptor = null) => InScopeAsync(interceptor, services =>
    {
        IRequestHandler<RefreshAccessToken, ApiAccessTokens> refresh = new RefreshAccessToken.Handler(services.GetRequiredService<SheetMusicContext>(),
            services.GetRequiredService<UserManager<ApplicationUser>>(), services.GetRequiredService<IConfiguration>(),
            services.GetRequiredService<AuditLog>());
        return refresh.Handle(new RefreshAccessToken(session.refresh_token), CancellationToken.None);
    });

    private async Task<T> InScopeAsync<T>(IInterceptor? interceptor, Func<IServiceProvider, Task<T>> action)
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddDataProtection();
        collection.AddAuthorizationCore();
        collection.AddHttpContextAccessor();
        collection.AddScoped<AuditLog>();
        collection.AddAuthentication();
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ConfigKeys.JwtSigningKey] = new string('k', 64) })
            .Build());
        collection.AddDbContext<SheetMusicContext>(options =>
        {
            options.UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null));
            if (interceptor is not null)
                options.AddInterceptors(interceptor);
        });
        collection.AddIdentityCore<ApplicationUser>(options => options.User.RequireUniqueEmail = true)
            .AddSignInManager()
            .AddEntityFrameworkStores<SheetMusicContext>()
            .AddDefaultTokenProviders();

        await using var services = collection.BuildServiceProvider();
        using var scope = services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private sealed class Pause
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WaitHereAsync()
        {
            if (reached.TrySetResult())
                await released.Task;
        }

        public async Task WaitUntilReachedAsync(Task operation)
        {
            await Task.WhenAny(reached.Task, operation).WaitAsync(TimeSpan.FromSeconds(30));
            if (operation.IsCompleted)
                await operation;
            reached.Task.IsCompleted.Should().BeTrue("the operation should have been intercepted");
        }

        public void Release() => released.TrySetResult();
    }

    private sealed class PauseBeforeSave : SaveChangesInterceptor
    {
        private readonly Pause pause = new();

        public Task WaitUntilReachedAsync(Task operation) => pause.WaitUntilReachedAsync(operation);

        public void Release() => pause.Release();

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await pause.WaitHereAsync();
            return result;
        }
    }

    private sealed class PauseBeforeCommit : DbTransactionInterceptor
    {
        private readonly Pause pause = new();

        public Task WaitUntilReachedAsync(Task operation) => pause.WaitUntilReachedAsync(operation);

        public void Release() => pause.Release();

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            // The user write commits with the outer transaction only; a transaction of its own would end too early.
            if (transaction.IsolationLevel == System.Data.IsolationLevel.Serializable)
                await pause.WaitHereAsync();
            return result;
        }
    }

    private sealed class FailRevocation : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE [RefreshTokens]"))
                throw new InvalidOperationException("Simulated failure");

            return ValueTask.FromResult(result);
        }
    }
}
