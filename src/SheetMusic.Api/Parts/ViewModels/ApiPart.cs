using System.Text.Json.Serialization;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Versioning;
using SheetMusic.Api.Parts;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Parts.ViewModels;

public class ApiPart
{
    /// <summary>
    /// Parameterless constructor required for JSON deserialization (e.g. in integration tests).
    /// </summary>
    public ApiPart()
    {
    }

    public ApiPart(MusicPart part)
    {
        Id = part.Id;
        OwnerOrganizationId = part.OrganizationId;
        Name = part.Name;
        SortOrder = part.SortOrder;
        Indexable = part.Indexable;
        AlwaysDisplay = part.AlwaysDisplay;
        IsScore = part.IsScore;
        InstrumentGroup = part.InstrumentGroup;
        Aliases = part.Aliases?.Where(a => a.Enabled).Select(a => a.Alias).ToList() ?? new List<string>();
    }

    public Guid Id { get; set; }

    public string Name { get; set; } = null!;

    public int SortOrder { get; set; }

    public bool Indexable { get; set; }

    public bool AlwaysDisplay { get; set; }

    public bool IsScore { get; set; }

    public InstrumentGroup? InstrumentGroup { get; set; }

    public List<string> Aliases { get; set; } = new List<string>();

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
