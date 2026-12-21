using MediatR;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Queries;

public class GetPartsZipAsStream(string setIdentifier) : IRequest<Stream>
{
    public string SetIdentifier { get; } = setIdentifier;

    public class Handler(IBlobClient blobClient, IMediator mediator, ILogger<Handler> logger) : IRequestHandler<GetPartsZipAsStream, Stream>
    {
        public async Task<Stream> Handle(GetPartsZipAsStream request, CancellationToken cancellationToken)
        {
            var set = await mediator.Send(new GetSet(request.SetIdentifier), cancellationToken);

            if (set is null)
                throw new NotFoundError(request.SetIdentifier, "Set was not found");

            var memstream = new MemoryStream();
            var skippedParts = 0;

            using (var zip = new ZipArchive(memstream, ZipArchiveMode.Create, true))
            {
                foreach (var partRelation in set.Parts)
                {
                    var id = new PartRelatedToSet(set.Id, partRelation.MusicPartId, set.OrganizationId);
                    Stream contents;
                    try
                    {
                        contents = await blobClient.GetMusicPartContentStreamAsync(id, cancellationToken);
                    }
                    catch (NotFoundError)
                    {
                        skippedParts++;
                        logger.LogWarning(
                            "Skipping part {PartId} ({PartName}) in zip download of set {SetId}: part file is missing in blob storage",
                            partRelation.MusicPartId, partRelation.Part.Name, set.Id);
                        continue;
                    }

                    await using (contents)
                    {
                        var entry = zip.CreateEntry($"{partRelation.Part.Name}.pdf");
                        using var entryStream = entry.Open();
                        await contents.CopyToAsync(entryStream, cancellationToken);
                        await entryStream.FlushAsync(cancellationToken);
                    }
                }
            }

            // A set with parts where none has a file would otherwise yield an empty zip; report it as not found like
            // the single part download does. A set without parts still returns an empty zip.
            if (set.Parts.Count > 0 && skippedParts == set.Parts.Count)
            {
                await memstream.DisposeAsync();
                throw new NotFoundError($"sets/{set.Id}/zip", "No part files were found for set");
            }

            return memstream;
        }
    }
}