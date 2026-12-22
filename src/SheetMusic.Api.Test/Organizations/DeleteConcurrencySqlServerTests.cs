using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Organizations.Commands;
using SheetMusic.Api.Organizations.Errors;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Organizations;

/// <summary>
/// Content added between the emptiness check and the delete (#589). Needs a real SQL Server: the in-memory provider
/// has no transactions. The concurrent insert is started after the checks, right before the delete is saved.
/// </summary>
[Collection(Collections.SqlServer)]
public class DeleteConcurrencySqlServerTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext setupDb = sqlServer.CreateContextForNewDatabase();
    private readonly Organization organization = new() { Id = Guid.NewGuid(), Name = "Concurrent", ShortName = "C", Slug = "concurrent" };

    public async Task InitializeAsync()
    {
        await setupDb.Database.MigrateAsync();
        setupDb.Organizations.Add(organization);
        await setupDb.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await setupDb.Database.EnsureDeletedAsync();
        await setupDb.DisposeAsync();
    }

    [Fact]
    public async Task DeleteOrganization_ShouldNotCascadeIntoBandAddedAfterTheCheck()
    {
        var band = new Band { Id = Guid.NewGuid(), OrganizationId = organization.Id, Name = "Late band", ShortName = "LB" };
        var concurrent = new ConcurrentInsert(() => InsertAsync(band));
        await using var db = CreateContext(concurrent);
        var auditLog = new AuditLog(db, new HttpContextAccessor(), Mock.Of<IServiceScopeFactory>(),
            TestAuditLog.Throttle(Mock.Of<IServiceScopeFactory>()), TimeProvider.System, NullLogger<AuditLog>.Instance);
        var handler = new DeleteOrganization.Handler(db, Mock.Of<IBlobClient>(), auditLog, NullLogger<DeleteOrganization.Handler>.Instance);

        var deleteError = await Record.ExceptionAsync(() => handler.Handle(new DeleteOrganization(organization.Id), CancellationToken.None));
        var insertError = await Record.ExceptionAsync(() => concurrent.Insert!);

        AssertExactlyOneSucceeded<OrganizationNotEmptyError>(deleteError, insertError);
        (await setupDb.Organizations.AnyAsync(o => o.Id == organization.Id)).Should().Be(insertError is null);
        (await setupDb.Bands.AnyAsync(b => b.Id == band.Id)).Should().Be(insertError is null);
    }

    [Fact]
    public async Task DeleteBand_ShouldGiveConflictOrRejectMembershipAddedAfterTheCheck()
    {
        var band = new Band { Id = Guid.NewGuid(), OrganizationId = organization.Id, Name = "Band", ShortName = "B" };
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = "late@user.com", NormalizedUserName = "LATE@USER.COM" };
        await InsertAsync(band, user);
        var membership = new Membership { Id = Guid.NewGuid(), UserId = user.Id, OrganizationId = organization.Id, BandId = band.Id, Role = Roles.Musikant };
        var concurrent = new ConcurrentInsert(() => InsertAsync(membership));
        await using var db = CreateContext(concurrent);

        var deleteError = await Record.ExceptionAsync(() =>
            new DeleteBand.Handler(db, TestAuditLog.For(db)).Handle(new DeleteBand(organization.Id, band.Id), CancellationToken.None));
        var insertError = await Record.ExceptionAsync(() => concurrent.Insert!);

        AssertExactlyOneSucceeded<BandNotEmptyError>(deleteError, insertError);
        (await setupDb.Bands.AnyAsync(b => b.Id == band.Id)).Should().Be(insertError is null);
        (await setupDb.Memberships.AnyAsync(m => m.Id == membership.Id)).Should().Be(insertError is null);
    }

    private static void AssertExactlyOneSucceeded<TConflict>(Exception? deleteError, Exception? insertError)
        where TConflict : Exception
    {
        if (insertError is null)
            deleteError.Should().BeOfType<TConflict>("content that was committed must turn the delete into a 409");
        else
            deleteError.Should().BeNull($"the insert failed ({insertError.Message}), so the delete must have won");
    }

    private async Task InsertAsync(params object[] entities)
    {
        await using var db = CreateContext();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    private SheetMusicContext CreateContext(params IInterceptor[] interceptors) => new(
        new DbContextOptionsBuilder<SheetMusicContext>()
            // Retries deadlocks like production does.
            .UseSqlServer(setupDb.Database.GetConnectionString(), sql => sql.EnableRetryOnFailure())
            .AddInterceptors(interceptors)
            .Options,
        TestTenant.For(organization.Id));

    private sealed class ConcurrentInsert(Func<Task> insert) : SaveChangesInterceptor
    {
        public Task? Insert { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Insert is null)
            {
                Insert = Task.Run(insert, cancellationToken);
                // With the range locks held the insert blocks until commit, so don't wait for it any longer than this.
                await Task.WhenAny(Insert, Task.Delay(TimeSpan.FromSeconds(3), cancellationToken));
            }

            return result;
        }
    }
}
