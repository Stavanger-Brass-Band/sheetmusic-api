using SheetMusic.Api.Audit;
using System;

namespace SheetMusic.Api.Sets;

/// <summary>Audit action names and reason codes of sets and their part files (see docs/audit-log.md).</summary>
internal static class SetAudit
{
    public const string Created = "set.created";
    public const string Updated = "set.updated";
    public const string Deleted = "set.deleted";

    /// <summary>A new set was removed again because importing its parts failed (#538).</summary>
    public const string CreationReverted = "set.creation.reverted";

    public const string PartFileAdded = "set.part-file.added";
    public const string PartFileMoved = "set.part-file.moved";
    public const string PartFileDeleted = "set.part-file.deleted";

    /// <summary>A platform admin removed an empty or non-PDF part file (#637).</summary>
    public const string InvalidPartFileDeleted = "set.invalid-part-file.deleted";

    public const string PartAlreadyAdded = "part-already-added";

    public static AuditEntry Set(string action, Guid setId, Guid organizationId) =>
        new(action, "set") { TargetId = setId, OrganizationId = organizationId };

    /// <summary>The set is the target; the part is kept beside it, as are both parts of a move.</summary>
    public static AuditEntry PartFile(string action, Guid setId, Guid organizationId, Guid partId, Guid? replacementPartId = null) =>
        Set(action, setId, organizationId) with
        {
            RouteIds = replacementPartId is null ? $"partId={partId}" : $"partId={partId};replacementPartId={replacementPartId}"
        };
}
