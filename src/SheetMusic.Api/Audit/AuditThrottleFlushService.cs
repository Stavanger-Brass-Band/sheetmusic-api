using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using SheetMusic.Api.Configuration;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit;

/// <summary>Writes <see cref="AuditThrottle"/>'s summaries as they fall due, and what is left on shutdown.</summary>
public sealed class AuditThrottleFlushService(AuditThrottle throttle, TimeProvider timeProvider, IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(configuration.GetValue<int?>(ConfigKeys.AuditAggregationFlushIntervalSeconds) ?? 60);
        using var timer = new PeriodicTimer(interval, timeProvider);

        while (await timer.WaitForNextTickAsync(stoppingToken))
            await throttle.SweepAsync(stoppingToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await throttle.FlushAsync(cancellationToken);
    }
}
