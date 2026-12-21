namespace SheetMusic.Api.Database.Entities;

public class Organization
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string ShortName { get; set; } = null!;
    public string Slug { get; set; } = null!;
    public string? LogoBlobName { get; set; }
    public bool Inactive { get; set; }
    public List<Band> Bands { get; set; } = [];
    public List<Membership> Memberships { get; set; } = [];
}
