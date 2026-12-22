using SheetMusic.Api.Sets;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.BlobStorage;

public interface IBlobClient
{
    Task AddMusicPartContentAsync(PartRelatedToSet identifier, Stream contentStream, CancellationToken cancellationToken);
    Task EnsureContainerExistsAsync();
    Task<byte[]> GetMusicPartContentAsync(PartRelatedToSet identifier, CancellationToken cancellationToken = default);
    Task<Stream> GetMusicPartContentStreamAsync(PartRelatedToSet identifier, CancellationToken cancellationToken = default);
    Task DeleteSetContentAsync(Guid setId, Guid? organizationId);
    /// <summary>Deletes every blob under <c>{organizationId}/</c>. Only for an organization that is being deleted.</summary>
    Task DeleteOrganizationContentAsync(Guid organizationId);
    Task<bool> HasPdfFileAsync(PartRelatedToSet identifier, CancellationToken cancellationToken = default);
    Task DeletePartContentAsync(PartRelatedToSet identifier);
    Task AddProfilePictureAsync(string blobName, Stream contentStream, CancellationToken cancellationToken);
    Task<Stream> GetProfilePictureAsync(string blobName, CancellationToken cancellationToken);
    Task DeleteProfilePictureAsync(string blobName, CancellationToken cancellationToken);
    Task AddOrganizationLogoAsync(string blobName, Stream contentStream, CancellationToken cancellationToken);
    Task<Stream> GetOrganizationLogoAsync(string blobName, CancellationToken cancellationToken);
    Task DeleteOrganizationLogoAsync(string blobName, CancellationToken cancellationToken);
}
