namespace SheetMusic.Api.Users;

/// <summary>Audit action names for roles, memberships and part assignments (<c>docs/audit-log.md</c>).</summary>
public static class MembershipAuditActions
{
    public const string RoleAssigned = "membership.role.assigned";
    public const string RoleRemoved = "membership.role.removed";
    public const string MemberAdded = "membership.member.added";
    public const string PartsAssigned = "membership.parts.assigned";

    public const string LastAdminReason = "last-admin";
}
