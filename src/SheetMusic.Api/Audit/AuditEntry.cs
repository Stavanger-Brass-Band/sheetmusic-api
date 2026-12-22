using System;

namespace SheetMusic.Api.Audit;

/// <summary>
/// What a caller of <see cref="AuditLog"/> says about an operation. Time, actor, trace id and outcome are filled in
/// by the writer. Only ids, role names and codes belong here.
/// </summary>
/// <param name="Action">Stable action name, e.g. <c>organization.admin.appointed</c>.</param>
/// <param name="TargetType">The kind of thing acted on, e.g. <c>user</c>.</param>
public sealed record AuditEntry(string Action, string TargetType)
{
    public Guid? TargetId { get; init; }

    /// <summary>
    /// The organization whose Admins may see the event. Leave <c>null</c> for platform and account events only; use
    /// <see cref="Database.Entities.AuditEvent.UnknownOrganizationId"/> when finding the organization failed.
    /// </summary>
    public Guid? OrganizationId { get; init; }

    public Guid? BandId { get; init; }
    public string? RoleName { get; init; }

    /// <summary>Stable code saying why the operation was refused or failed, e.g. <c>last-admin</c>.</summary>
    public string? ReasonCode { get; init; }

    public string? RouteIds { get; init; }

    /// <summary>
    /// Overrides the actor taken from the request, for requests that are not authenticated yet, e.g. a password login.
    /// </summary>
    public Guid? ActorUserId { get; init; }

    /// <summary>
    /// Set for events an anonymous request can repeat. Applies to events written outside a change, not to
    /// <see cref="AuditLog.Add"/>.
    /// </summary>
    public AuditThrottling Throttling { get; init; }
}
