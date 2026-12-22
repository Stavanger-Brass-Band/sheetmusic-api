using System;
using System.Text.Json.Serialization;

namespace SheetMusic.Api.Database.Entities;

/// <summary>Who performed the audited operation.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AuditActorKind>))]
public enum AuditActorKind
{
    User,
    Anonymous
}

/// <summary>How the audited operation ended.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AuditOutcome>))]
public enum AuditOutcome
{
    Succeeded,
    Refused,
    Failed
}

/// <summary>
/// One row in the append-only audit log (#601). Holds ids, role names and codes only: never names, e-mail addresses,
/// titles, passwords or tokens. There are no foreign keys, so events survive the deletion of what they describe.
/// Written through <see cref="Audit.AuditLog"/>; see <c>docs/audit-log.md</c>.
/// </summary>
public class AuditEvent
{
    public const int ActionMaxLength = 100;
    public const int TargetTypeMaxLength = 50;
    public const int ReasonCodeMaxLength = 100;
    public const int RoleNameMaxLength = 256;
    public const int RouteIdsMaxLength = 400;
    public const int TraceIdMaxLength = 64;

    /// <summary>
    /// <see cref="OrganizationId"/> of an event that concerns an organization that couldn't be determined. It is no
    /// organization's id and isn't <c>null</c>, so neither the organization nor the platform log returns it.
    /// </summary>
    public static readonly Guid UnknownOrganizationId = Guid.Empty;

    public Guid Id { get; init; }

    /// <summary>UTC.</summary>
    public DateTimeOffset OccurredAt { get; init; }

    public Guid? ActorUserId { get; init; }
    public AuditActorKind ActorKind { get; init; }

    /// <summary>Stable action name, e.g. <c>organization.admin.appointed</c>.</summary>
    public string Action { get; init; } = null!;

    public string TargetType { get; init; } = null!;
    public Guid? TargetId { get; init; }

    /// <summary><c>null</c> for a platform- or account-level event, which the tenant query filter hides.</summary>
    public Guid? OrganizationId { get; init; }

    public Guid? BandId { get; init; }
    public AuditOutcome Outcome { get; init; }
    public string? ReasonCode { get; init; }

    /// <summary>The role that was assigned or removed, for role and membership events.</summary>
    public string? RoleName { get; init; }

    /// <summary>The id route values of a request refused with 403, e.g. <c>organizationId=…;userId=…</c>.</summary>
    public string? RouteIds { get; init; }

    public string TraceId { get; init; } = null!;

    /// <summary>The number of occurrences a summary event stands for (#709); <c>null</c> for a single occurrence.</summary>
    public int? RepeatCount { get; init; }
}
