using SheetMusic.Api.Audit;
using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Parts;

/// <summary>Audit action names, target types and reason codes of the part register (see docs/audit-log.md).</summary>
internal static class PartAudit
{
    public const string Created = "part.created";
    public const string Updated = "part.updated";
    public const string Deleted = "part.deleted";
    public const string AliasAdded = "part.alias.added";
    public const string AliasRemoved = "part.alias.removed";
    public const string IndexRebuilt = "part.index.rebuilt";

    public const string PartTarget = "part";
    public const string OrganizationTarget = "organization";

    public const string PartInUse = "part-in-use";
    public const string AliasInUse = "alias-in-use";
    public const string IndexRebuildFailed = "index-rebuild-failed";

    public static AuditEntry Entry(string action, MusicPart part) => Entry(action, part.Id, part.OrganizationId);

    public static AuditEntry Entry(string action, Guid partId, Guid organizationId) =>
        new(action, PartTarget) { TargetId = partId, OrganizationId = organizationId };
}
