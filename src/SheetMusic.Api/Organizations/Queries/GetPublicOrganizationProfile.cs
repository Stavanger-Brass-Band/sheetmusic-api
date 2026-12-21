using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;

namespace SheetMusic.Api.Organizations.Queries;

/// <summary>
/// Anonymous lookup of an active organization's public profile by exact slug, for the login page (#518).
/// <see cref="Database.Entities.Organization"/> is not tenant-filtered, so this is a dedicated unfiltered read without
/// <c>IgnoreQueryFilters</c>; it is listed as an approved path on <see cref="SheetMusicContext"/>. Unknown and inactive
/// slugs throw the same <see cref="NotFoundError"/> so the endpoint can't tell them apart.
/// </summary>
public sealed class GetPublicOrganizationProfile(string slug) : IRequest<GetPublicOrganizationProfile.Result>
{
    public string Slug { get; } = slug;

    public sealed record Result(string Name, string ShortName, string Slug, string? LogoBlobName);

    internal static NotFoundError NotFound() => new("organizations/by-slug", "Organization not found");

    public sealed class Handler(SheetMusicContext db) : IRequestHandler<GetPublicOrganizationProfile, Result>
    {
        public async Task<Result> Handle(GetPublicOrganizationProfile request, CancellationToken cancellationToken) =>
            await db.Organizations
                .AsNoTracking()
                .Where(o => o.Slug == request.Slug && !o.Inactive)
                .Select(o => new Result(o.Name, o.ShortName, o.Slug, o.LogoBlobName))
                .FirstOrDefaultAsync(cancellationToken)
            ?? throw NotFound();
    }
}

/// <summary>
/// Anonymous logo download by slug (#518). Only the blob referenced by the organization's
/// <see cref="Database.Entities.Organization.LogoBlobName"/> is read; the caller can't name a blob.
/// </summary>
public sealed class GetPublicOrganizationLogo(string slug) : IRequest<GetOrganizationLogo.Result>
{
    public string Slug { get; } = slug;

    public sealed class Handler(IMediator mediator, IBlobClient blobClient) : IRequestHandler<GetPublicOrganizationLogo, GetOrganizationLogo.Result>
    {
        public async Task<GetOrganizationLogo.Result> Handle(GetPublicOrganizationLogo request, CancellationToken cancellationToken)
        {
            var profile = await mediator.Send(new GetPublicOrganizationProfile(request.Slug), cancellationToken);
            if (profile.LogoBlobName is not { } blobName)
                throw GetPublicOrganizationProfile.NotFound();

            try
            {
                var content = await blobClient.GetOrganizationLogoAsync(blobName, cancellationToken);
                return new GetOrganizationLogo.Result(content, OrganizationLogoFormat.GetContentType(blobName), Path.GetFileNameWithoutExtension(blobName));
            }
            catch (FileNotFoundException)
            {
                throw GetPublicOrganizationProfile.NotFound();
            }
        }
    }
}
