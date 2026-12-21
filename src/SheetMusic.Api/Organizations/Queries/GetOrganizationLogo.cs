using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;

namespace SheetMusic.Api.Organizations.Queries;

/// <summary>Gets an organization's logo. The caller must already have checked that the user is a member.</summary>
public sealed class GetOrganizationLogo(Guid organizationId) : IRequest<GetOrganizationLogo.Result>
{
    public Guid OrganizationId { get; } = organizationId;

    public sealed record Result(Stream Content, string ContentType, string Version);

    public sealed class Handler(SheetMusicContext db, IBlobClient blobClient) : IRequestHandler<GetOrganizationLogo, Result>
    {
        public async Task<Result> Handle(GetOrganizationLogo request, CancellationToken cancellationToken)
        {
            var blobName = await db.Organizations
                .Where(o => o.Id == request.OrganizationId)
                .Select(o => o.LogoBlobName)
                .FirstOrDefaultAsync(cancellationToken);
            if (blobName is null)
                throw new NotFoundError($"organizations/{request.OrganizationId}/logo", "Logo not found");

            try
            {
                var content = await blobClient.GetOrganizationLogoAsync(blobName, cancellationToken);
                return new Result(content, OrganizationLogoFormat.GetContentType(blobName), Path.GetFileNameWithoutExtension(blobName));
            }
            catch (FileNotFoundException)
            {
                throw new NotFoundError($"organizations/{request.OrganizationId}/logo", "Logo not found");
            }
        }
    }
}
