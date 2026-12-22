using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>The audit log's guarantees on SQL Server (#683).</summary>
[Collection(Collections.SqlServer)]
public class AuditEventTransactionTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly FailCommitOnce failure = new();
    private ServiceProvider services = null!;
    private IServiceScope scope = null!;

    private SheetMusicContext RequestDb => scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
    private AuditLog AuditLog => scope.ServiceProvider.GetRequiredService<AuditLog>();

    public async Task InitializeAsync()
    {
        await db.Database.MigrateAsync();

        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
        collection.AddDbContext<SheetMusicContext>(options => options
            .UseSqlServer(db.Database.GetConnectionString(),
                sql => sql.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(1), errorNumbersToAdd: null))
            .AddInterceptors(failure));
        collection.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        collection.AddSingleton(TimeProvider.System);
        collection.AddSingleton<AuditThrottle>();
        collection.AddScoped<AuditLog>();
        services = collection.BuildServiceProvider();
        scope = services.CreateScope();
    }

    public async Task DisposeAsync()
    {
        scope.Dispose();
        await services.DisposeAsync();
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task Add_ShouldWriteExactlyOneEvent_WhenTheChangeCommits()
    {
        var organization = NewOrganization();

        await ChangeAsync(organization);

        var audited = (await db.AuditEvents.IgnoreQueryFilters().ToListAsync()).Should().ContainSingle().Subject;
        audited.TargetId.Should().Be(organization.Id);
        audited.Outcome.Should().Be(AuditOutcome.Succeeded);
        audited.ActorKind.Should().Be(AuditActorKind.Anonymous);
    }

    [Fact]
    public async Task Add_ShouldWriteNothing_WhenTheChangeRollsBack()
    {
        var organization = NewOrganization();

        var change = () => ChangeAsync(organization, () => throw new InvalidOperationException("Rolled back"));

        await change.Should().ThrowAsync<InvalidOperationException>();
        (await db.AuditEvents.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.Organizations.AnyAsync(o => o.Id == organization.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Add_ShouldWriteExactlyOneEvent_WhenTheTransactionIsRetried()
    {
        failure.Enabled = true;
        var organization = NewOrganization();

        await ChangeAsync(organization);

        failure.Failed.Should().BeTrue();
        (await db.AuditEvents.IgnoreQueryFilters().CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task RecordRefused_ShouldKeepTheEvent_WhenTheRequestRollsBack()
    {
        var organization = NewOrganization();

        var change = () => ChangeAsync(organization, () => throw new InvalidOperationException("Refused"));
        await change.Should().ThrowAsync<InvalidOperationException>();
        await AuditLog.RecordRefusedAsync(new AuditEntry("organization.created", "organization") { ReasonCode = "test" });

        var audited = (await db.AuditEvents.IgnoreQueryFilters().ToListAsync()).Should().ContainSingle().Subject;
        audited.Outcome.Should().Be(AuditOutcome.Refused);
        audited.ReasonCode.Should().Be("test");
    }

    [Fact]
    public async Task QueryFilter_ShouldOnlyShowTheCallersOrganizations()
    {
        var organizationA = Guid.NewGuid();
        await AuditLog.RecordFailedAsync(new AuditEntry("a", "test") { OrganizationId = organizationA });
        await AuditLog.RecordFailedAsync(new AuditEntry("b", "test") { OrganizationId = Guid.NewGuid() });
        await AuditLog.RecordFailedAsync(new AuditEntry("platform", "test"));

        await using var tenantDb = new SheetMusicContext(
            new DbContextOptionsBuilder<SheetMusicContext>().UseSqlServer(db.Database.GetConnectionString()).Options,
            TestTenant.For(organizationA));

        (await tenantDb.AuditEvents.Select(e => e.Action).ToListAsync()).Should().Equal("a");
    }

    [Theory]
    [InlineData(EntityState.Modified)]
    [InlineData(EntityState.Deleted)]
    public async Task SaveChanges_ShouldRefuseToUpdateOrDeleteAnEvent(EntityState state)
    {
        await AuditLog.RecordFailedAsync(new AuditEntry("a", "test"));
        var audited = await db.AuditEvents.IgnoreQueryFilters().SingleAsync();

        db.Entry(audited).State = state;
        var save = () => db.SaveChangesAsync();

        await save.Should().ThrowAsync<InvalidOperationException>().WithMessage("Audit events cannot be*");
    }

    private Task ChangeAsync(Organization organization, Action? beforeCommit = null) =>
        RequestDb.ExecuteSerializableAsync(async () =>
        {
            RequestDb.Organizations.Add(organization);
            AuditLog.Add(new AuditEntry("organization.created", "organization")
            {
                TargetId = organization.Id,
                OrganizationId = organization.Id
            });
            await RequestDb.SaveChangesAsync();
            beforeCommit?.Invoke();
        }, CancellationToken.None);

    private static Organization NewOrganization()
    {
        var id = Guid.NewGuid();
        return new Organization { Id = id, Name = $"Audit {id:N}", ShortName = "A", Slug = $"audit-{id:N}" };
    }

    private sealed class FailCommitOnce : DbTransactionInterceptor
    {
        public bool Enabled { get; set; }
        public bool Failed { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!Enabled || Failed)
                return ValueTask.FromResult(result);

            Failed = true;
            throw new TimeoutException("Simulated transient failure");
        }
    }
}
