using System.Text.Json.Serialization;
using SheetMusic.Api.Database.Entities;
using System;

namespace SheetMusic.Api.Sets.ViewModels;

public class ApiCategory
{
    public ApiCategory()
    {
    }

    public ApiCategory(Category category)
    {
        Id = category.Id;
        OwnerOrganizationId = category.OrganizationId;
        Name = category.Name;
        Inactive = category.Inactive;
    }

    public Guid Id { get; set; }

    public string? Name { get; set; }

    public bool Inactive { get; set; }

    /// <summary>
    /// Id of the owning organization. Only included in API v2 responses.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? OrganizationId { get; set; }

    [JsonIgnore]
    internal Guid OwnerOrganizationId { get; set; }

    internal void IncludeOwnerIds() => OrganizationId = OwnerOrganizationId == Guid.Empty ? null : OwnerOrganizationId;
}
