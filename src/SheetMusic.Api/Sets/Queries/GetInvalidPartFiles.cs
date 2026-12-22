using MediatR;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Sets.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets.Queries;

/// <summary>
/// Checks one page of stored part files across all organizations.
/// </summary>
public class GetInvalidPartFiles(Guid? after, int limit) : IRequest<ApiInvalidPartFilePage>
{
    public Guid? After { get; } = after;
    public int Limit { get; } = limit;

    public class Handler(IBlobClient blobClient, SheetMusicContext db, AuditLog auditLog, ILogger<Handler> logger)
        : IRequestHandler<GetInvalidPartFiles, ApiInvalidPartFilePage>
    {
        public async Task<ApiInvalidPartFilePage> Handle(GetInvalidPartFiles request, CancellationToken cancellationToken)
        {
            var query = StoredPartFiles.AllParts(db).AsNoTracking();
            if (request.After is { } after)
                query = query.Where(part => part.Id.CompareTo(after) > 0);

            // One extra row tells whether there is another page.
            var parts = await query.OrderBy(part => part.Id).Take(request.Limit + 1).ToListAsync(cancellationToken);
            var page = parts.Take(request.Limit).ToList();

            var invalid = new List<ApiInvalidPartFile>();
            var missing = new List<ApiInvalidPartFile>();
            var unreadable = new List<ApiInvalidPartFile>();
            var failed = new List<ApiInvalidPartFile>();
            foreach (var part in page)
            {
                StoredPartFile file;
                try
                {
                    file = await StoredPartFiles.InspectAsync(blobClient, part, cancellationToken);
                }
                // One broken blob must not block the pages after it.
                catch (BlobInteractionError error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    logger.LogError(error, "Could not read the file of part {PartId} on set {SetId}", part.MusicPartId, part.SetId);
                    failed.Add(new ApiInvalidPartFile(part, null));
                    continue;
                }

                if (file.State == StoredPartFileState.Invalid)
                    invalid.Add(new ApiInvalidPartFile(part, file.SizeInBytes));
                else if (file.State == StoredPartFileState.Unreadable)
                    unreadable.Add(new ApiInvalidPartFile(part, file.SizeInBytes));
                else if (file.State == StoredPartFileState.Missing)
                    missing.Add(new ApiInvalidPartFile(part, null));
            }

            // A platform admin reading across organizations is recorded once per page, as a platform event.
            auditLog.Add(new AuditEntry("set.invalid-part-files.listed", "set-part"));
            await db.SaveChangesAsync(cancellationToken);

            return new ApiInvalidPartFilePage(invalid, unreadable, missing, failed, page.Count, parts.Count > request.Limit ? page[^1].Id : null);
        }
    }
}
