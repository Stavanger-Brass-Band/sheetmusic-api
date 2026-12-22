using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit;

/// <summary>Whether, and how, <see cref="AuditThrottle"/> limits an event written outside a change (#709).</summary>
public enum AuditThrottling
{
    /// <summary>Every occurrence is written.</summary>
    None,

    /// <summary>About a real account: the first occurrence of each key each day is always written.</summary>
    Account,

    /// <summary>About no account, or an inactive one, which anyone can create: nothing is guaranteed per target.</summary>
    Unproven
}

/// <summary>
/// Bounds how many rows repeated anonymous requests add to the audit log, without losing that they happened. Events are
/// counted per action, reason, target and actor; what isn't written individually is written later as one summary row
/// with <see cref="AuditEvent.RepeatCount"/>. State is in memory, per replica. See <c>docs/audit-log.md</c>.
/// </summary>
public sealed class AuditThrottle(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IConfiguration configuration,
    ILogger<AuditThrottle> logger)
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    private readonly int perKeyPerHour = configuration.GetValue<int?>(ConfigKeys.AuditAggregationPerKeyPerHour) ?? 5;
    private readonly int dailyBudget = configuration.GetValue<int?>(ConfigKeys.AuditAggregationDailyBudget) ?? 500;
    private readonly int maxTrackedKeys = configuration.GetValue<int?>(ConfigKeys.AuditAggregationMaxTrackedKeys) ?? 10_000;

    private readonly Lock gate = new();
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly Dictionary<Key, State> states = [];
    private List<AuditEvent> unwritten = [];
    private DateOnly day;
    private int budget;

    /// <summary>Whether to write this occurrence now. If not, it is counted for a later summary row.</summary>
    internal bool TryAdmit(AuditEvent auditEvent, AuditThrottling throttling)
    {
        lock (gate)
        {
            var now = timeProvider.GetUtcNow();
            RollOver(now);
            var hour = HourOf(now);

            var key = new Key(auditEvent.Action, auditEvent.ReasonCode, auditEvent.TargetId, auditEvent.ActorUserId);
            var collapsed = false;
            if (!states.TryGetValue(key, out var state))
            {
                // Real accounts are bounded in number; anything else shares a key once there are too many.
                if (throttling == AuditThrottling.Unproven && states.Count >= maxTrackedKeys)
                {
                    collapsed = true;
                    key = key with { TargetId = null, ActorUserId = null };
                }

                if (!states.TryGetValue(key, out state))
                    states[key] = state = new State { Hour = hour };
            }

            if (state.Hour != hour)
            {
                QueueHourlySummary(state);
                state.Hour = hour;
                state.WrittenThisHour = 0;
            }

            state.IsAccount |= throttling == AuditThrottling.Account;

            if (throttling == AuditThrottling.Account && !state.FirstOfDayWritten)
            {
                state.FirstOfDayWritten = true;
                state.WrittenThisHour++;
                return true;
            }

            if (state.WrittenThisHour < perKeyPerHour && budget > 0)
            {
                budget--;
                state.WrittenThisHour++;
                return true;
            }

            state.Pending++;
            state.Last = collapsed ? Copy(auditEvent, null, withoutIds: true) : auditEvent;
            return false;
        }
    }

    /// <summary>
    /// Writes the summaries that are due: those of an hour that has ended, while the daily budget lasts, and the
    /// closing ones of a day that has ended. Never throws.
    /// </summary>
    public Task SweepAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            var now = timeProvider.GetUtcNow();
            RollOver(now);
            var hour = HourOf(now);

            foreach (var state in states.Values.Where(s => s.Hour < hour))
                QueueHourlySummary(state);
        }

        return WriteAsync(cancellationToken);
    }

    /// <summary>Writes every pending count now, whether or not it is due, as on shutdown. Never throws.</summary>
    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            RollOver(timeProvider.GetUtcNow());
            QueueAllSummaries();
        }

        return WriteAsync(cancellationToken);
    }

    private static long HourOf(DateTimeOffset time) => time.UtcTicks / TimeSpan.TicksPerHour;

    private void RollOver(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (today <= day)
            return;

        QueueAllSummaries();
        states.Clear();
        budget = dailyBudget;
        day = today;
    }

    private void QueueHourlySummary(State state)
    {
        if (state.Pending == 0 || budget <= 0)
            return;

        budget--;
        unwritten.Add(Copy(state.Last!, state.Pending));
        state.Pending = 0;
    }

    // Outside the budget: one row for each account key, and one for each action and reason of everything else.
    private void QueueAllSummaries()
    {
        var pending = states.Values.Where(s => s.Pending > 0).ToList();

        unwritten.AddRange(pending.Where(s => s.IsAccount).Select(s => Copy(s.Last!, s.Pending)));

        foreach (var group in pending.Where(s => !s.IsAccount).GroupBy(s => (s.Last!.Action, s.Last.ReasonCode)))
        {
            var last = group.MaxBy(s => s.Last!.OccurredAt)!.Last!;
            unwritten.Add(Copy(last, group.Sum(s => s.Pending), withoutIds: group.Count() > 1));
        }

        foreach (var state in pending)
            state.Pending = 0;
    }

    private async Task WriteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await writing.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            List<AuditEvent> batch;
            lock (gate)
            {
                (batch, unwritten) = (unwritten, []);
            }

            if (batch.Count == 0)
                return;

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(WriteTimeout);
                await using var scope = scopeFactory.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
                // New ids, so that a retry can't collide with a save that committed but was reported as failed.
                context.AuditEvents.AddRange(batch.Select(e => Copy(e, e.RepeatCount)));
                await context.SaveChangesAsync(timeout.Token);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to write {Count} summary audit events; trying again later", batch.Count);
                lock (gate)
                {
                    unwritten = batch.Concat(unwritten).TakeLast(maxTrackedKeys).ToList();
                }
            }
        }
        finally
        {
            writing.Release();
        }
    }

    private static AuditEvent Copy(AuditEvent source, int? repeatCount, bool withoutIds = false) => new()
    {
        Id = Guid.NewGuid(),
        OccurredAt = source.OccurredAt,
        ActorUserId = withoutIds ? null : source.ActorUserId,
        ActorKind = withoutIds ? AuditActorKind.Anonymous : source.ActorKind,
        Action = source.Action,
        TargetType = source.TargetType,
        TargetId = withoutIds ? null : source.TargetId,
        OrganizationId = source.OrganizationId,
        BandId = source.BandId,
        Outcome = source.Outcome,
        ReasonCode = source.ReasonCode,
        RoleName = source.RoleName,
        RouteIds = source.RouteIds,
        TraceId = source.TraceId,
        RepeatCount = repeatCount
    };

    private readonly record struct Key(string Action, string? ReasonCode, Guid? TargetId, Guid? ActorUserId);

    private sealed class State
    {
        public long Hour;
        public int WrittenThisHour;
        public bool FirstOfDayWritten;
        public bool IsAccount;
        public int Pending;

        /// <summary>The latest occurrence that was only counted; a summary is a copy of it.</summary>
        public AuditEvent? Last;
    }
}
