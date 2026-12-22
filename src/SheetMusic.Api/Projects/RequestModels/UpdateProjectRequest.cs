using SheetMusic.Api.Configuration;
using System;

namespace SheetMusic.Api.Projects.RequestModels;

public class UpdateProjectRequest
{
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    public string? Comments { get; set; }

    public DateTime StartDate { get; set; }

    public DateTime EndDate { get; set; }
}
