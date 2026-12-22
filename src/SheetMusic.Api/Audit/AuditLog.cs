using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using System;
using System.Diagnostics;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Audit;

/// <summary>Writes the audit log. How to audit a new operation: <c>docs/audit-log.md</c>.</summary>
public class AuditLog(
    SheetMusicContext db,
    IHttpContextAccessor httpContextAccessor,
    IServiceScopeFactory scopeFactory,
    AuditThrottle throttle,
    TimeProvider timeProvider,
    ILogger<AuditLog> logger)
{
    private static readonly object RefusalRecordedKey = new();
    private static readonly TimeSpan SeparateWriteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Records a successful change. The event is only added to the request's <see cref="SheetMusicContext"/>: the
    /// caller's next <c>SaveChangesAsync</c> writes it, so it commits or rolls back with the change. Call it inside
    /// the <c>ExecuteSerializableAsync</c> operation, before the <c>SaveChangesAsync</c> that saves the change.
    /// </summary>
    public void Add(AuditEntry entry) => db.AuditEvents.Add(Create(entry, AuditOutcome.Succeeded));

    /// <summary>
    /// Records an attempt that was refused. Written immediately on its own context, so it survives the request's
    /// rollback; call it outside any <c>ExecuteSerializableAsync</c> operation. Never throws.
    /// </summary>
    public Task RecordRefusedAsync(AuditEntry entry) => WriteSeparatelyAsync(entry, AuditOutcome.Refused);

    /// <summary>Like <see cref="RecordRefusedAsync"/>, for an attempt that failed rather than being refused.</summary>
    public Task RecordFailedAsync(AuditEntry entry) => WriteSeparatelyAsync(entry, AuditOutcome.Failed);

    /// <summary>
    /// Like <see cref="RecordRefusedAsync"/>, for a successful request that changes nothing in the database, so there
    /// is no save for <see cref="Add"/> to join and the audit log must not change the response.
    /// </summary>
    public Task RecordSucceededAsync(AuditEntry entry) => WriteSeparatelyAsync(entry, AuditOutcome.Succeeded);

    /// <summary>Whether this request already has a refused event, so no generic one is needed for its 403.</summary>
    internal static bool HasRecordedRefusal(HttpContext context) => context.Items.ContainsKey(RefusalRecordedKey);

    private async Task WriteSeparatelyAsync(AuditEntry entry, AuditOutcome outcome)
    {
        try
        {
            var auditEvent = Create(entry, outcome);
            if (entry.Throttling != AuditThrottling.None && !throttle.TryAdmit(auditEvent, entry.Throttling))
                return;

            // Not the request's cancellation token: a caller that goes away must not lose the event.
            using var timeout = new CancellationTokenSource(SeparateWriteTimeout);
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
            context.AuditEvents.Add(auditEvent);
            await context.SaveChangesAsync(timeout.Token);

            if (outcome == AuditOutcome.Refused && httpContextAccessor.HttpContext is { } httpContext)
                httpContext.Items[RefusalRecordedKey] = true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to write {Outcome} audit event {Action}", outcome, entry.Action);
        }
    }

    private AuditEvent Create(AuditEntry entry, AuditOutcome outcome)
    {
        var httpContext = httpContextAccessor.HttpContext;
        var actorUserId = entry.ActorUserId ?? GetUserId(httpContext?.User);

        return new AuditEvent
        {
            Id = Guid.NewGuid(),
            OccurredAt = timeProvider.GetUtcNow(),
            ActorUserId = actorUserId,
            ActorKind = actorUserId is null ? AuditActorKind.Anonymous : AuditActorKind.User,
            Action = entry.Action,
            TargetType = entry.TargetType,
            TargetId = entry.TargetId,
            OrganizationId = entry.OrganizationId,
            BandId = entry.BandId,
            Outcome = outcome,
            ReasonCode = entry.ReasonCode,
            RoleName = entry.RoleName,
            RouteIds = entry.RouteIds,
            TraceId = Activity.Current?.TraceId.ToHexString() ?? httpContext?.TraceIdentifier ?? string.Empty
        };
    }

    private static Guid? GetUserId(ClaimsPrincipal? user) =>
        user?.Identity is { IsAuthenticated: true } identity && Guid.TryParse(identity.Name, out var userId) ? userId : null;
}
