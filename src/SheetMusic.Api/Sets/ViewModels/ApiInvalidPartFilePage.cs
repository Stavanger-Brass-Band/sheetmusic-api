using SheetMusic.Api.Database.Entities;
using System;
using System.Collections.Generic;

namespace SheetMusic.Api.Sets.ViewModels;

/// <summary>
/// The result of checking one page of stored part files.
/// </summary>
/// <param name="Invalid">Parts whose file is empty or not a PDF; these can be removed</param>
/// <param name="Unreadable">Parts whose file looks like a PDF but could not be parsed, for example because it is
/// password-protected; reported only, they cannot be removed here</param>
/// <param name="Missing">Parts without any stored file; reported only, they cannot be removed here</param>
/// <param name="Failed">Parts whose file storage could not read, so nothing is known about it</param>
/// <param name="Checked">Number of parts in this page, including the failed ones</param>
/// <param name="NextCursor">Pass as <c>after</c> to check the next page; null when this is the last page</param>
public record ApiInvalidPartFilePage(IReadOnlyList<ApiInvalidPartFile> Invalid, IReadOnlyList<ApiInvalidPartFile> Unreadable,
    IReadOnlyList<ApiInvalidPartFile> Missing, IReadOnlyList<ApiInvalidPartFile> Failed, int Checked, Guid? NextCursor);

/// <summary>
/// A part on a set, with <paramref name="SizeInBytes"/> null when no file was read.
/// </summary>
public record ApiInvalidPartFile(Guid Id, Guid OrganizationId, Guid SetId, string SetTitle, Guid PartId, string PartName, long? SizeInBytes)
{
    public ApiInvalidPartFile(SheetMusicPart partOnSet, long? sizeInBytes)
        : this(partOnSet.Id, partOnSet.Set.OrganizationId, partOnSet.SetId, partOnSet.Set.Title, partOnSet.MusicPartId, partOnSet.Part.Name, sizeInBytes)
    {
    }
}
