using System.Text.Json.Serialization;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Versioning;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Sets.ViewModels;

public class ApiSet
{
    public ApiSet()
    {

    }

    public ApiSet(SheetMusicSet set)
    {
        Id = set.Id;
        OwnerOrganizationId = set.OrganizationId;
        ArchiveNumber = set.ArchiveNumber;
        Title = set.Title;
        Composer = set.Composer;
        Arranger = set.Arranger;
        SoleSellingAgent = set.SoleSellingAgent;
        MissingParts = set.MissingParts;
        RecordingUrl = set.RecordingUrl;
        HasBeenScanned = set.Parts?.Any() ?? false;
        BorrowedFrom = set.BorrowedFrom;
        BorrowedDateTime = set.BorrowedDateTime;
        Categories = set.Categories?.Where(c => c.Category != null).Select(c => new ApiCategory(c.Category)).ToList() ?? new List<ApiCategory>();
    }

    /// <summary>
    /// Identifier in DB
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Number in physical archive
    /// </summary>
    public int ArchiveNumber { get; set; }

    public string? Title { get; set; }
    public string? Composer { get; set; }
    public string? Arranger { get; set; }
    public string? SoleSellingAgent { get; set; }
    public string? MissingParts { get; set; }
    public string? RecordingUrl { get; set; }
    public bool HasBeenScanned { get; set; }

    public bool Borrowed => BorrowedFrom != null;
    public string? BorrowedFrom { get; set; }
    public DateTimeOffset? BorrowedDateTime { get; set; }

    /// <summary>
    /// Download pdf of parts for set on this URL
    /// </summary>
    public string ZipDownloadUrl { get; set; } = null!;

    /// <summary>
    /// List parts of set on this URL
    /// </summary>
    public string PartsUrl { get; set; } = null!;

    /// <summary>
    /// A list of parts for the set, if included
    /// </summary>
    public List<ApiSheetMusicPart>? Parts { get; set; }

    /// <summary>
    /// The projects connected to the set, if included
    /// </summary>
    public List<ApiProjectSummary>? Projects { get; set; }

    /// <summary>
    /// The categories assigned to this set
    /// </summary>
    public List<ApiCategory> Categories { get; set; } = new List<ApiCategory>();

    /// <summary>
    /// Id of the owning organization. Only included in API v2 responses.
    /// </summary>
    [AddedInApiVersion(2)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? OrganizationId { get; set; }

    [JsonIgnore]
    internal Guid OwnerOrganizationId { get; set; }

    internal void IncludeOwnerIds() => OrganizationId = OwnerOrganizationId == Guid.Empty ? null : OwnerOrganizationId;
}
