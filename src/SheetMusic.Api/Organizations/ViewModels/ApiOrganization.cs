using SheetMusic.Api.Database.Entities;

namespace SheetMusic.Api.Organizations.ViewModels;

public sealed class ApiOrganization(Organization organization)
{
    public Guid Id { get; } = organization.Id;
    public string Name { get; } = organization.Name;
    public string ShortName { get; } = organization.ShortName;
    public string Slug { get; } = organization.Slug;

    /// <summary>
    /// Path of the current logo, relative to the API root, or <c>null</c> without a logo. Changes on every upload,
    /// so it can be cached indefinitely.
    /// </summary>
    public string? LogoUrl { get; } = organization.LogoBlobName is null
        ? null
        : $"organizations/{organization.Id}/logo?v={Path.GetFileNameWithoutExtension(organization.LogoBlobName)}";
}
