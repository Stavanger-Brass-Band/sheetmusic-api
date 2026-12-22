using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SheetMusic.Api.Sets.Commands;
using SheetMusic.Api.Sets.Queries;
using SheetMusic.Api.Sets.ViewModels;
using SheetMusic.Api.Users.Authorization;
using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets;

/// <summary>
/// Finds broken stored part files and removes the empty or non-PDF ones (#637), across all organizations. Platform
/// admin only.
/// </summary>
[ApiVersion("2.0")]
[Authorize(Roles = Roles.PlatformAdmin)]
[ApiController]
[Route("sheetmusic/invalid-part-files")]
[Produces("application/json")]
public class InvalidPartFilesController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// Check one page of stored part files and list those that are empty or not a PDF, unreadable, missing or could
    /// not be read from storage. Call again with <c>after</c> set to <c>nextCursor</c> until it is null to cover every
    /// organization.
    /// </summary>
    /// <param name="after">The <c>nextCursor</c> of the previous page; omit for the first page</param>
    /// <param name="limit">Number of part files to read in this call, 1 to 200</param>
    /// <param name="cancellationToken"></param>
    /// <response code="200">The problem part files found in this page; storage read failures are listed in <c>failed</c></response>
    /// <response code="400">Invalid cursor or limit</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    [HttpGet]
    [ProducesResponseType<ApiInvalidPartFilePage>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiInvalidPartFilePage>> GetInvalidPartFiles([FromQuery] Guid? after, [FromQuery, Range(1, 200)] int limit = 50, CancellationToken cancellationToken = default)
    {
        // [Range] only documents the bounds; DataAnnotations validation is off (#613).
        if (limit is < 1 or > 200)
        {
            ModelState.AddModelError(nameof(limit), "limit must be between 1 and 200");
            return ValidationProblem(ModelState);
        }

        return await mediator.Send(new GetInvalidPartFiles(after, limit), cancellationToken);
    }

    /// <summary>
    /// Remove a part, and its file, after checking again that the file is empty or not a PDF. The real file can then
    /// be uploaded.
    /// </summary>
    /// <param name="id">The <c>id</c> of an item in the list of invalid part files</param>
    /// <param name="cancellationToken"></param>
    /// <response code="204">The part and its file are removed</response>
    /// <response code="401">Authorization header is invalid or missing</response>
    /// <response code="403">The caller is not a platform admin</response>
    /// <response code="404">Part not found</response>
    /// <response code="409">A stored copy of the file is a valid or unreadable PDF, or there is no stored file</response>
    /// <response code="424">Storage failed while reading; nothing was removed</response>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status424FailedDependency)]
    public async Task<IActionResult> RemoveInvalidPartFile(Guid id, CancellationToken cancellationToken)
    {
        await mediator.Send(new RemoveInvalidPartFile(id), cancellationToken);
        return NoContent();
    }
}
