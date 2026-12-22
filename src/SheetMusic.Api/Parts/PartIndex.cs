using Azure.Search.Documents.Indexes;
using SheetMusic.Api.Database.Entities;
using System.Linq;
using System.Text.Json.Serialization;

namespace SheetMusic.Api.Parts;

public class PartIndex
{
    [SimpleField(IsKey = true)]
    [JsonPropertyName("id")]
    public string Id { get; set; } = null!;

    [SearchableField(IsFilterable = true)]
    [JsonPropertyName("partName")]
    public string PartName { get; set; } = null!;

    [SearchableField(IsFilterable = true)]
    [JsonPropertyName("aliases")]
    public string[] Aliases { get; set; } = null!;

    /// <summary>The owning organization (#511). Every query must filter on it, see <see cref="PartSearchFilter"/>.</summary>
    [SimpleField(IsFilterable = true)]
    [JsonPropertyName("organizationId")]
    public string OrganizationId { get; set; } = null!;

    /// <summary>The document for <paramref name="part"/>, which must have its aliases loaded.</summary>
    public static PartIndex From(MusicPart part) => new()
    {
        Id = part.Id.ToString(),
        PartName = part.Name,
        OrganizationId = part.OrganizationId.ToString(),
        Aliases = part.Aliases.Where(a => a.Enabled).Select(a => a.Alias).ToArray()
    };
}
