using SheetMusic.Api.Configuration;
using System;

namespace SheetMusic.Api.Projects.RequestModels;

public class NewProjectRequest
{
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    public DateTime StartDate { get; set; }

    public DateTime EndDate { get; set; }

    public string? Comments { get; set; }
}
