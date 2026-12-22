using Microsoft.AspNetCore.Identity;

namespace SheetMusic.Api.Database.Entities;

public class ApplicationUser : IdentityUser<Guid>
{
    // Enforced by the request validators only; the column is unbounded and may hold longer names.
    public const int NameMaxLength = 200;

    public string? DisplayName { get; set; }
    public string? ProfilePictureBlobName { get; set; }
    public Guid? ProfilePictureVersion { get; set; }
    public bool Inactive { get; set; } = true;
    public DateTimeOffset? LastLoginAt { get; set; }
    public List<Musician> Musicians { get; set; } = [];

    /// <summary>
    /// An invited account whose owner has not set a password yet. The login time is checked too, because the test
    /// data anonymisation script blanks the password of accounts that have been in use.
    /// </summary>
    public bool NeverActivated => PasswordHash is null && LastLoginAt is null;
}
