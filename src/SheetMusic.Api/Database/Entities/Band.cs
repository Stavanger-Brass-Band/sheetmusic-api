namespace SheetMusic.Api.Database.Entities;

public class Band
{
    public const int NameMaxLength = 200;

    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string ShortName { get; set; } = null!;
    public int SortOrder { get; set; }
    public bool Inactive { get; set; }
    /// <summary>Whether anonymous <c>POST users/register</c> may join this band (organization opt-in, #563).</summary>
    public bool AllowSelfRegistration { get; set; }
    public List<Membership> Memberships { get; set; } = [];
}
