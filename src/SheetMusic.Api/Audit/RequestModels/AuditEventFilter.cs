using Microsoft.AspNetCore.Mvc;
using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Audit.RequestModels;

/// <summary>Query string of the audit log endpoints. Filters that are given must all match.</summary>
public class AuditEventFilter
{
    public const int MaxLimit = 200;

    /// <summary>Only events at or after this time, e.g. <c>2026-01-31T12:00:00Z</c>.</summary>
    [FromQuery(Name = "from")]
    public DateTimeOffset? From { get; set; }

    /// <summary>Only events before this time.</summary>
    [FromQuery(Name = "to")]
    public DateTimeOffset? To { get; set; }

    /// <summary>Only events by this user.</summary>
    [FromQuery(Name = "actorUserId")]
    public Guid? ActorUserId { get; set; }

    /// <summary>Only this action, exactly, e.g. <c>organization.admin.appointed</c>.</summary>
    [FromQuery(Name = "action")]
    public string? Action { get; set; }

    /// <summary>Only events on this kind of target, e.g. <c>user</c>.</summary>
    [FromQuery(Name = "targetType")]
    public string? TargetType { get; set; }

    /// <summary>Only events on this target.</summary>
    [FromQuery(Name = "targetId")]
    public Guid? TargetId { get; set; }

    /// <summary>Only <c>Succeeded</c>, <c>Refused</c> or <c>Failed</c> events.</summary>
    [FromQuery(Name = "outcome")]
    public AuditOutcome? Outcome { get; set; }

    /// <summary>The <c>nextCursor</c> of the previous page; omit for the newest events.</summary>
    [FromQuery(Name = "after")]
    public string? After { get; set; }

    /// <summary>Events per page, 1 to 200.</summary>
    [FromQuery(Name = "limit")]
    public int Limit { get; set; } = 50;
}
