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
using SheetMusic.Api.Errors;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using SheetMusic.Api.Users.Commands;
using SheetMusic.Api.Users.Errors;
using System;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>Hard deleting a user on SQL Server when the execution strategy retries the transaction (#670).</summary>
[Collection(Collections.SqlServer)]
public class DeleteUserTransactionTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private const string Blob = "profile-pictures/target.webp";

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly Mock<IBlobClient> blobClient = new();
    private Guid callerId;
    private readonly Organization otherOrganization = new() { Id = Guid.NewGuid(), Name = "Other", ShortName = "O", Slug = "other" };
    private readonly ApplicationUser target = new()
    {
        Id = Guid.NewGuid(),
        UserName = "target@user.com",
        NormalizedUserName = "TARGET@USER.COM",
        Email = "target@user.com",
        DisplayName = "Target",
        SecurityStamp = Guid.NewGuid().ToString(),
        ProfilePictureBlobName = Blob
    };

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();
        callerId = TestCaller.AddAdmin(db, TenantSeed.StavangerBrassBandOrganizationId).Id;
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
    public async Task HardDelete_ShouldSucceedAndDeleteTheBlob_WhenTheCommitSucceedsButIsReportedAsFailed()
    {
        var failure = new FailOnce { Committed = true };

        await HardDeleteAsync(failure);

        failure.Failed.Should().BeTrue();
        (await db.Users.AnyAsync(u => u.Id == target.Id)).Should().BeFalse();
        // The event survives the account and its memberships.
        var audited = (await db.AuditEvents.IgnoreQueryFilters().ToListAsync()).Should().ContainSingle().Subject;
        audited.Action.Should().Be("user.deleted");
        audited.TargetId.Should().Be(target.Id);
        audited.OrganizationId.Should().Be(TenantSeed.StavangerBrassBandOrganizationId);
        blobClient.Verify(client => client.DeleteProfilePictureAsync(Blob, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HardDelete_ShouldCheckAccessAgain_WhenTheCommitFails()
    {
        var failure = new FailOnce { Committing = true, BeforeRetry = JoinOtherOrganizationAsync };

        var delete = () => HardDeleteAsync(failure);

        await delete.Should().ThrowAsync<AccountActionForbiddenError>();
        (await db.Users.AnyAsync(u => u.Id == target.Id)).Should().BeTrue();
        blobClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task HardDelete_ShouldReturnNotFound_WhenSomeoneElseDeletesTheUserAfterAFailedAttempt()
    {
        var failure = new FailOnce
        {
            Deleting = true,
            BeforeRetry = () => db.Users.Where(u => u.Id == target.Id).ExecuteDeleteAsync()
        };

        var delete = () => HardDeleteAsync(failure);

        await delete.Should().ThrowAsync<NotFoundError>();
        failure.Failed.Should().BeTrue();
        blobClient.VerifyNoOtherCalls();
    }

    private async Task HardDeleteAsync(IInterceptor interceptor)
    {
        var tenant = TestTenant.ForUser(callerId, TenantSeed.StavangerBrassBandOrganizationId);
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddAuthorizationCore();
        collection.AddSingleton<IAuthorizationHandler>(new OrganizationRoleAuthorizationHandler(tenant));
        collection.AddDbContext<SheetMusicContext>(options => options
            .UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null))
            .AddInterceptors(interceptor));
        collection.AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<SheetMusicContext>();

        await using var services = collection.BuildServiceProvider();
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
        var access = new UserAdministrationAccess(context, tenant, scope.ServiceProvider.GetRequiredService<IAuthorizationService>());
        IRequestHandler<DeleteUser> handler = new DeleteUser.Handler(
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>(),
            context,
            access,
            blobClient.Object,
            NullLogger<DeleteUser.Handler>.Instance,
            TestAudit.UserAccounts(scope.ServiceProvider, context, access));
        var caller = TestCaller.Principal(callerId);

        await handler.Handle(new DeleteUser(target.Id, caller, hardDelete: true), CancellationToken.None);
    }

    private async Task JoinOtherOrganizationAsync()
    {
        db.Add(new Membership { Id = Guid.NewGuid(), OrganizationId = otherOrganization.Id, UserId = target.Id, Role = Roles.Musikant });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Throws one transient error at the chosen point, then runs <see cref="BeforeRetry"/> when the next attempt
    /// starts its transaction.
    /// </summary>
    private sealed class FailOnce : DbCommandInterceptor, IDbTransactionInterceptor
    {
        public bool Deleting { get; init; }
        public bool Committing { get; init; }
        public bool Committed { get; init; }
        public Func<Task>? BeforeRetry { get; init; }
        public bool Failed { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Deleting && command.CommandText.Contains("DELETE FROM [AspNetUsers]"))
                Fail();

            return ValueTask.FromResult(result);
        }

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (Failed && BeforeRetry is not null)
                await BeforeRetry();

            return result;
        }

        public ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Committing)
                Fail();

            return ValueTask.FromResult(result);
        }

        public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (Committed)
                Fail();

            return Task.CompletedTask;
        }

        private void Fail()
        {
            if (Failed)
                return;

            Failed = true;
            throw new TimeoutException("Simulated transient failure");
        }
    }
}
