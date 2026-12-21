using System.ComponentModel.DataAnnotations;

namespace SheetMusic.Api.Organizations.RequestModels;

public class BandRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(Database.Entities.Band.NameMaxLength)]
    public string Name { get; set; } = null!;

    [Required]
    [MinLength(1)]
    public string ShortName { get; set; } = null!;

    public int SortOrder { get; set; }

    public bool Inactive { get; set; }

    /// <summary>Whether anonymous self-registration may join this band. Defaults to false.</summary>
    public bool AllowSelfRegistration { get; set; }
}
