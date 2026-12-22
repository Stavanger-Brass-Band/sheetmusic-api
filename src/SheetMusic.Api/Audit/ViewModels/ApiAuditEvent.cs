using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;

namespace SheetMusic.Api.Audit.ViewModels;

/// <summary>One audit event. Ids, role names and codes only; see <c>docs/audit-log.md</c>.</summary>
public record ApiAuditEvent(
    Guid Id,
    DateTimeOffset OccurredAt,
    Guid? ActorUserId,
    AuditActorKind ActorKind,
    string Action,
    string TargetType,
    Guid? TargetId,
    Guid? OrganizationId,
    Guid? BandId,
    AuditOutcome Outcome,
    string? ReasonCode,
    string? RoleName,
    string? RouteIds,
    string TraceId,
    int? RepeatCount)
{
    public ApiAuditEvent(AuditEvent e)
        : this(e.Id, e.OccurredAt, e.ActorUserId, e.ActorKind, e.Action, e.TargetType, e.TargetId, e.OrganizationId, e.BandId,
            e.Outcome, e.ReasonCode, e.RoleName, e.RouteIds, e.TraceId, e.RepeatCount)
    {
    }
}

/// <summary>A page of audit events, newest first.</summary>
/// <param name="Items">The events of this page</param>
/// <param name="NextCursor">Pass as <c>after</c>, with the same filters, for older events; null on the last page</param>
public record ApiAuditEventPage(IReadOnlyList<ApiAuditEvent> Items, string? NextCursor);
