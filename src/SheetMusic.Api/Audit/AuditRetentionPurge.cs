using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SheetMusic.Api.Database;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit;

/// <summary>
/// Removes audit events older than the retention period (#687), in every organization. This is the only code that
/// may delete audit events. Run by a scheduled job from the API image: <c>dotnet SheetMusic.Api.dll
/// --purge-audit-events</c>. See <c>docs/audit-log.md</c>.
/// </summary>
public sealed class AuditRetentionPurge(SheetMusicContext db, IConfiguration configuration)
{
    public const string CommandLineSwitch = "--purge-audit-events";
    public const string RetentionMonthsKey = "AuditLog:RetentionMonths";

    // Small enough to keep each delete short on the Basic tier and below SQL Server's lock escalation threshold.
    private const int DefaultBatchSize = 1000;
    private const int MaxRetentionMonths = 1200;

    /// <summary>
    /// Returns the process exit code: 0 when every expired event was removed, 1 when the run failed or the
    /// retention period is missing or invalid, in which case nothing is removed.
    /// </summary>
    public async Task<int> RunAsync(
        DateTimeOffset now,
        TextWriter output,
        int batchSize = DefaultBatchSize,
        CancellationToken cancellationToken = default)
    {
        if (!int.TryParse(configuration[RetentionMonthsKey], NumberStyles.None, CultureInfo.InvariantCulture, out var months)
            || months is < 1 or > MaxRetentionMonths)
        {
            output.WriteLine($"Audit retention purge: {RetentionMonthsKey} must be a whole number of months from 1 to {MaxRetentionMonths}; nothing was removed.");
            return 1;
        }

        var cutoff = now.ToUniversalTime().AddMonths(-months);
        var removed = 0;
        try
        {
            int batch;
            do
            {
                // A job without a tenant that purges every organization's events: IgnoreQueryFilters is
                // allowlisted here (#498, see SheetMusicContext).
                batch = await db.AuditEvents
                    .IgnoreQueryFilters()
                    .Where(e => e.OccurredAt < cutoff)
                    .OrderBy(e => e.OccurredAt)
                    .Take(batchSize)
                    .ExecuteDeleteAsync(cancellationToken);
                removed += batch;
            } while (batch == batchSize);
        }
        catch (Exception ex)
        {
            output.WriteLine($"Audit retention purge failed after removing {removed} events older than {cutoff:O}: {ex}");
            return 1;
        }

        output.WriteLine($"Audit retention purge: removed {removed} events older than {cutoff:O} ({months} months).");
        return 0;
    }

    /// <summary>Entry point for <c>dotnet SheetMusic.Api.dll --purge-audit-events</c>.</summary>
    public static async Task<int> RunAsAppEntryPointAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var purge = ActivatorUtilities.CreateInstance<AuditRetentionPurge>(scope.ServiceProvider);
        // Console rather than ILogger: the default log level is Warning, and every run must record its count.
        return await purge.RunAsync(DateTimeOffset.UtcNow, Console.Out);
    }
}
