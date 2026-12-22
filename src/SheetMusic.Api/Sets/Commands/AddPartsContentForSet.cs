using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Parts.Queries;
using SheetMusic.Api.Sets.Errors;
using SheetMusic.Api.Sets.Queries;
using SheetMusic.Api.Sets.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Commands;

public class AddPartsContentForSet(string setIdentifier, Stream zipFileStream) : IRequest
{
    public string SetIdentifier { get; } = setIdentifier;
    public Stream ZipFileStream { get; } = zipFileStream;

    public class Handler(
        ILogger<AddPartsContentForSet.Handler> logger,
        IMediator mediator,
        SheetMusicContext db,
        SheetMusicAgent agent,
        PartIndexUpdater indexUpdater,
        AuditLog auditLog) : IRequestHandler<AddPartsContentForSet>
    {
        public async Task Handle(AddPartsContentForSet request, CancellationToken cancellationToken)
        {
            var set = await mediator.Send(new GetSet(request.SetIdentifier), cancellationToken);

            if (set is null)
                throw new NotFoundError(request.SetIdentifier, "Set was not found");

            logger.LogInformation($"Resolver identifier '{request.SetIdentifier}' as set '{set.Id}'");

            var unresolvedParts = (set.MissingParts ?? string.Empty)
                .Split(',')
                .Select(part => part.Trim())
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .ToList();

            var unresolvedPartsChanged = false;
            var candidateNames = await db.MusicParts
                .AsNoTracking()
                .Where(part => part.OrganizationId == set.OrganizationId)
                .Select(part => part.Name)
                .ToListAsync(cancellationToken);

            using var zipArchive = await OpenReadableArchiveAsync(request.ZipFileStream, cancellationToken);
            var entries = zipArchive.Entries.Where(entry => !IsNotAPartFile(entry)).ToList();

            if (entries.Count == 0)
                throw new EmptyPartsZipError();

            // Validate everything up front, so a rejected zip leaves no parts, blobs or aliases behind.
            foreach (var entry in entries)
            {
                await using var candidate = entry.Open();
                await using var validated = await PdfContent.ReadValidatedAsync(candidate, cancellationToken, entry.Name);
            }

            // Resolve every entry before writing anything, so a conflicting zip leaves nothing behind either.
            var resolved = new List<(ZipArchiveEntry Entry, string PartName, MusicPart? Part, bool MatchedByAi)>();
            var aiMatches = new Dictionary<string, MusicPart>(StringComparer.OrdinalIgnoreCase);
            var takenPartIds = set.Parts.Select(setPart => setPart.MusicPartId).ToHashSet();

            foreach (var entry in entries)
            {
                var partName = Path.GetFileNameWithoutExtension(entry.Name);
                // An earlier AI match for the same name is not saved as an alias yet, so reuse it here.
                var part = await mediator.Send(new GetMusicPart(partName, set.OrganizationId), cancellationToken)
                    ?? aiMatches.GetValueOrDefault(partName);
                var matchedByAi = false;

                if (part is null)
                {
                    var modelMatch = await agent.ClassifyPartAsync(partName, candidateNames, cancellationToken);
                    if (!string.IsNullOrWhiteSpace(modelMatch))
                        part = await mediator.Send(new GetMusicPart(modelMatch, set.OrganizationId), cancellationToken);

                    if (part is not null)
                    {
                        matchedByAi = true;
                        aiMatches[partName] = part;
                    }
                }

                if (part is not null && !takenPartIds.Add(part.Id))
                {
                    await auditLog.RecordRefusedAsync(SetAudit.PartFile(SetAudit.PartFileAdded, set.Id, set.OrganizationId, part.Id)
                        with { ReasonCode = SetAudit.PartAlreadyAdded });
                    throw new MusicSetPartAlreadyAddedError(set.Title, part.Name);
                }

                resolved.Add((entry, partName, part, matchedByAi));
            }

            var aliasedPartIds = new HashSet<Guid>();

            // Aliases are saved one at a time, so index them even when a later entry fails.
            try
            {
                foreach (var (entry, partName, part, matchedByAi) in resolved)
                {
                    logger.LogInformation($"Processing entry {entry.Name}");

                    if (part is null)
                    {
                        if (!unresolvedParts.Any(p => string.Equals(p, partName, System.StringComparison.OrdinalIgnoreCase)))
                        {
                            unresolvedParts.Add(partName);
                            unresolvedPartsChanged = true;
                        }

                        logger.LogWarning("Could not match zip entry {EntryName} to a known part. Marking as unresolved.", entry.Name);
                        continue;
                    }

                    if (matchedByAi)
                    {
                        var aliasExists = await db.MusicPartAliases.AnyAsync(alias =>
                            alias.MusicPartId == part.Id && alias.Alias.ToLower() == partName.ToLower(), cancellationToken);
                        if (!aliasExists)
                        {
                            db.MusicPartAliases.Add(new MusicPartAlias
                            {
                                Id = Guid.NewGuid(),
                                Alias = partName,
                                Enabled = true,
                                MusicPartId = part.Id,
                            });
                            auditLog.Add(PartAudit.Entry(PartAudit.AliasAdded, part));
                            await db.SaveChangesAsync(cancellationToken);
                            aliasedPartIds.Add(part.Id);
                        }
                    }

                    logger.LogInformation($"Part identified as {part.Name}. Uploading.");

                    using var entryStream = entry.Open();
                    await mediator.Send(new AddPartOnSet(
                        set.Id.ToString(),
                        part.Id.ToString(),
                        entryStream,
                        matchedByAi ? "Ai" : "Human",
                        matchedByAi ? "gpt-5-mini" : null,
                        matchedByAi ? "part-v1" : null), cancellationToken);

                    if (unresolvedParts.RemoveAll(part => string.Equals(part, partName, StringComparison.OrdinalIgnoreCase)) > 0)
                        unresolvedPartsChanged = true;

                    logger.LogInformation($"Part '{part.Name}' successfully added to set '{set.Title}'");
                }

                if (unresolvedPartsChanged)
                {
                    set.MissingParts = string.Join(", ", unresolvedParts);
                    auditLog.Add(SetAudit.Set(SetAudit.Updated, set.Id, set.OrganizationId));
                    await db.SaveChangesAsync(cancellationToken);
                }
            }
            finally
            {
                await indexUpdater.UpdateAsync(aliasedPartIds);
            }
        }

        // Directory entries and the metadata files that macOS and Windows put in zips.
        private static bool IsNotAPartFile(ZipArchiveEntry entry) =>
            string.IsNullOrWhiteSpace(entry.Name)
            || entry.FullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)
            || entry.Name.StartsWith("._", StringComparison.Ordinal)
            || entry.Name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || entry.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || entry.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);

        // Parts are saved one at a time, so every entry must be readable before the first one is imported.
        private static async Task<ZipArchive> OpenReadableArchiveAsync(Stream zipFileStream, CancellationToken cancellationToken)
        {
            ZipArchive? zipArchive = null;
            try
            {
                zipArchive = new ZipArchive(zipFileStream);
                foreach (var entry in zipArchive.Entries)
                {
                    await using var entryStream = entry.Open();
                    await entryStream.CopyToAsync(Stream.Null, cancellationToken);
                }

                return zipArchive;
            }
            // ZipArchive reports an empty or non-zip stream as ArgumentOutOfRangeException.
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or IOException)
            {
                zipArchive?.Dispose();
                throw new InvalidPartsZipError(ex);
            }
        }
    }
}

