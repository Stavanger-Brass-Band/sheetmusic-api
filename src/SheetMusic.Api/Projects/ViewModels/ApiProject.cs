using System.Text.Json.Serialization;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Versioning;
using System;

namespace SheetMusic.Api.Projects.ViewModels;

public class ApiProject
{
    /// <summary>
    /// Parameterless constructor required for JSON deserialization (e.g. in integration tests).
    /// </summary>
    public ApiProject()
    {
    }

    public ApiProject(Project project)
    {
        Id = project.Id;
        OwnerBandId = project.BandId;
        Name = project.Name;
        Comments = project.Comments;
        StartDate = project.StartDate;
        EndDate = project.EndDate;
    }

    public Guid Id { get; set; }

    public string Name { get; set; } = null!;

    public string? Comments { get; set; }

    public DateTime StartDate { get; set; }

    public DateTime EndDate { get; set; }

    /// <summary>
    /// Id of the owning band. Only included in API v2 responses.
    /// </summary>
    [AddedInApiVersion(2)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? BandId { get; set; }

    [JsonIgnore]
    internal Guid OwnerBandId { get; set; }

    internal void IncludeOwnerIds() => BandId = OwnerBandId == Guid.Empty ? null : OwnerBandId;
}
