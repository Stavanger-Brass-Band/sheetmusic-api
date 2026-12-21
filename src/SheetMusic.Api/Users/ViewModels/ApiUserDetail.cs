using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Parts.ViewModels;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace SheetMusic.Api.Users.ViewModels;

public class ApiUserDetail : ApiUser
{
    public ApiUserDetail(ApplicationUser user, IEnumerable<string> roles, IEnumerable<MusicPart> parts, IReadOnlyList<ApiUserMembership>? memberships = null) : base(user)
    {
        Roles = roles.ToList();
        Parts = parts.Select(part => new ApiPart(part)).ToList();
        Memberships = memberships;
    }

    public IReadOnlyList<string> Roles { get; }
    public IReadOnlyList<ApiPart> Parts { get; }

    /// <summary>
    /// The user's roles grouped per organization, and per band for band roles (<c>band</c> is <c>null</c> for
    /// organization-wide roles). When viewing another user, only organizations the caller is a member of are included.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ApiUserMembership>? Memberships { get; }
}
