namespace SheetMusic.Api.Database.Entities;

/// <summary>
/// One role held by a user. <see cref="BandId"/> = null means the role applies to the whole organization;
/// otherwise it applies to that band only. A user with several roles has one row per role.
/// </summary>
public class Membership
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public ApplicationUser User { get; set; } = null!;
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = null!;
    public Guid? BandId { get; set; }
    public Band? Band { get; set; }

    /// <summary>
    /// Role name, using the same values as the Identity roles in <see cref="Users.Authorization.Roles"/>.
    /// </summary>
    public string Role { get; set; } = null!;
}
