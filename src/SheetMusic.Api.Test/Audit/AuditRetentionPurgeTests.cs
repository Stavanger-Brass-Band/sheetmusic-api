using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using SheetMusic.Api.Audit;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Test.Infrastructure;
using SheetMusic.Api.Test.Infrastructure.TestCollections;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>The retention purge (#687). On SQL Server: the in-memory provider has no bulk delete.</summary>
[Collection(Collections.SqlServer)]
public class AuditRetentionPurgeTests(SqlServerFixture sqlServer) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2027, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly SheetMusicContext db = sqlServer.CreateContextForNewDatabase();
    private readonly StringWriter output = new();

    public Task InitializeAsync() => db.Database.MigrateAsync();

    public async Task DisposeAsync()
    {
        await db.Database.EnsureDeletedAsync();
        await db.DisposeAsync();
    }

    [Fact]
    public async Task RunAsync_ShouldRemoveOnlyExpiredEventsOfAllOrganizationsInBatches()
    {
        var cutoff = Now.AddMonths(-12);
        var organizations = new Guid?[] { Guid.NewGuid(), Guid.NewGuid(), null };
        var expired = organizations.SelectMany(id => new[] { NewEvent(cutoff.AddSeconds(-1), id), NewEvent(cutoff.AddYears(-1), id) }).ToList();
        var kept = organizations.SelectMany(id => new[] { NewEvent(cutoff, id), NewEvent(Now, id) }).ToList();
        await SaveAsync([.. expired, .. kept]);
        var deletes = new DeleteCounter();

        var exitCode = await RunAsync(deletes, batchSize: 4);

        exitCode.Should().Be(0);
        (await RemainingIdsAsync()).Should().BeEquivalentTo(kept.Select(e => e.Id));
        deletes.Count.Should().Be(2);
        output.ToString().Should().Contain("removed 6 events");

        (await RunAsync(new DeleteCounter(), batchSize: 4)).Should().Be(0);
        (await RemainingIdsAsync()).Should().HaveCount(kept.Count);
        output.ToString().Should().Contain("removed 0 events");
    }

    [Fact]
    public async Task RunAsync_ShouldFailAndReportTheCount_WhenADeleteFails()
    {
        await SaveAsync([.. Enumerable.Range(1, 3).Select(i => NewEvent(Now.AddYears(-2).AddDays(i), null))]);

        var exitCode = await RunAsync(new DeleteCounter { FailOn = 2 }, batchSize: 2);

        exitCode.Should().Be(1);
        output.ToString().Should().Contain("failed after removing 2 events");
        (await RemainingIdsAsync()).Should().ContainSingle();
    }

    private async Task<int> RunAsync(DeleteCounter interceptor, int batchSize)
    {
        var options = new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer(db.Database.GetConnectionString())
            .AddInterceptors(interceptor)
            .Options;
        await using var context = new SheetMusicContext(options);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AuditRetentionPurge.RetentionMonthsKey] = "12" })
            .Build();

        return await new AuditRetentionPurge(context, configuration).RunAsync(Now, output, batchSize);
    }

    private async Task SaveAsync(AuditEvent[] events)
    {
        db.AuditEvents.AddRange(events);
        await db.SaveChangesAsync();
    }

    private Task<List<Guid>> RemainingIdsAsync() => db.AuditEvents.IgnoreQueryFilters().Select(e => e.Id).ToListAsync();

    private static AuditEvent NewEvent(DateTimeOffset occurredAt, Guid? organizationId) => new()
    {
        Id = Guid.NewGuid(),
        OccurredAt = occurredAt,
        OrganizationId = organizationId,
        Action = "organization.created",
        TargetType = "organization",
        TraceId = "trace"
    };

    private sealed class DeleteCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }
        public int? FailOn { get; init; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (++Count == FailOn)
                throw new InvalidOperationException("Database unavailable");

            return ValueTask.FromResult(result);
        }
    }
}

public class AuditRetentionPurgeSettingTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-12")]
    [InlineData("12.5")]
    [InlineData("twelve")]
    [InlineData("100000")]
    public async Task RunAsync_ShouldFailWithoutTouchingTheDatabase_WhenTheRetentionPeriodIsMissingOrInvalid(string? months)
    {
        // No server behind this context: any attempt to delete would report a failed run instead.
        await using var db = new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>()
            .UseSqlServer("Server=invalid.invalid;Database=none;Connect Timeout=1")
            .Options);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AuditRetentionPurge.RetentionMonthsKey] = months })
            .Build();
        var output = new StringWriter();

        var exitCode = await new AuditRetentionPurge(db, configuration).RunAsync(DateTimeOffset.UtcNow, output);

        exitCode.Should().Be(1);
        output.ToString().Should().Contain("nothing was removed");
    }
}
