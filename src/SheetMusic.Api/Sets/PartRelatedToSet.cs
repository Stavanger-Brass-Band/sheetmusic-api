using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Sets;

/// <summary>
/// Identifies the PDF for a music part on a set. Files live at <c>{organizationId}/{setId}/{partId}.pdf</c> (#510);
/// <see cref="LegacyBlobPath"/> is the pre-tenant <c>{setId}/{partId}.pdf</c> location that is still read as a
/// fallback and deleted alongside the new path until the old files are removed (#515).
/// </summary>
public class PartRelatedToSet(Guid setId, Guid partId, Guid? organizationId)
{
    /// <summary>
    /// Identifies the PDF for <paramref name="partId"/> on the set of <paramref name="partOnSet"/>. The set navigation
    /// must be loaded: a missing <c>Set</c> would otherwise look like an un-backfilled set and silently use the legacy path.
    /// </summary>
    public static PartRelatedToSet ForSetOf(SheetMusicPart partOnSet, Guid partId)
    {
        var set = partOnSet.Set
            ?? throw new InvalidOperationException($"Set navigation of part assignment {partOnSet.Id} is not loaded; include it to resolve the note blob path (#510)");
        return new PartRelatedToSet(partOnSet.SetId, partId, set.OrganizationId);
    }

    public static PartRelatedToSet For(SheetMusicPart partOnSet) => ForSetOf(partOnSet, partOnSet.MusicPartId);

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
