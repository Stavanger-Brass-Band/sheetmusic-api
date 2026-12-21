using SheetMusic.Api.Organizations.Queries;

namespace SheetMusic.Api.Organizations.ViewModels;

/// <summary>Public organization profile for the login page (#518). Deliberately exposes nothing beyond these fields.</summary>
public sealed class ApiPublicOrganization(GetPublicOrganizationProfile.Result organization)
{
    public string Name { get; } = organization.Name;
    public string ShortName { get; } = organization.ShortName;
    public string Slug { get; } = organization.Slug;

    /// <summary>
    /// Anonymous logo path, relative to the API root, or <c>null</c> without a logo. Changes on every upload, so it
    /// can be cached indefinitely.
    /// </summary>
    public string? LogoUrl { get; } = organization.LogoBlobName is null
        ? null
        : $"organizations/by-slug/{Uri.EscapeDataString(organization.Slug)}/logo?v={Path.GetFileNameWithoutExtension(organization.LogoBlobName)}";
}
