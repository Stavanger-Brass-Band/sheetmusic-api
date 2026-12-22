using SheetMusic.Api.Audit;
using SheetMusic.Api.Database.Entities;

namespace SheetMusic.Api.Sets;

/// <summary>Audit action names, target types and reason codes of categories (see docs/audit-log.md).</summary>
internal static class CategoryAudit
{
    public const string Created = "category.created";
    public const string Updated = "category.updated";
    public const string Deleted = "category.deleted";
    public const string AssignedToSet = "set.category.assigned";
    public const string RemovedFromSet = "set.category.removed";

    public const string CategoryTarget = "category";
    public const string SetTarget = "set";

    public const string CategoryInUse = "category-in-use";
    public const string CategoryOtherOrganization = "category-other-organization";

    public static AuditEntry Entry(string action, Category category) =>
        new(action, CategoryTarget) { TargetId = category.Id, OrganizationId = category.OrganizationId };

    public static AuditEntry Entry(string action, SheetMusicSet set) =>
        new(action, SetTarget) { TargetId = set.Id, OrganizationId = set.OrganizationId };
}
