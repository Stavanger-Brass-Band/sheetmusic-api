using System;

namespace SheetMusic.Api.Sets;

/// <summary>
/// Identifies the PDF for a music part on a set. Files live at <c>{organizationId}/{setId}/{partId}.pdf</c> (#510);
/// <see cref="LegacyBlobPath"/> is the pre-tenant <c>{setId}/{partId}.pdf</c> location that is still read as a
/// fallback and deleted alongside the new path until the old files are removed (#515).
/// </summary>
public class PartRelatedToSet(Guid setId, Guid partId, Guid? organizationId)
{
    public Guid SetId { get; set; } = setId;

    public Guid PartId { get; set; } = partId;

    /// <summary>
    /// Owning organization of the set. Null only for sets not yet backfilled (#492); those keep using the
    /// legacy path so their files stay reachable without inventing an owner.
    /// </summary>
    public Guid? OrganizationId { get; set; } = organizationId;

    public string BlobPath => OrganizationId is { } organization ? $"{organization}/{SetId}/{PartId}.pdf" : LegacyBlobPath;

    public string LegacyBlobPath => $"{SetId}/{PartId}.pdf";

    public bool HasLegacyFallback => BlobPath != LegacyBlobPath;
}
