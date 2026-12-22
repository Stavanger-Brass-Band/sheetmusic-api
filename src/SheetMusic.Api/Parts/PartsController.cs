using MediatR;
using Microsoft.AspNetCore.Authorization;
using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using SheetMusic.Api.Versioning;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database;
using SheetMusic.Api.Errors;
using SheetMusic.Api.OData;
using SheetMusic.Api.OData.MVC;
using SheetMusic.Api.Parts.Commands;
using SheetMusic.Api.Parts.Errors;
using SheetMusic.Api.Parts.Queries;
using SheetMusic.Api.Parts.RequestModels;
using SheetMusic.Api.Parts.ViewModels;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Parts;

/// <summary>
/// This controller contains endpoints for manipulating Parts resources. 
/// Not to be confused with parts that belongs to a set, that is a different resource.
/// 
/// PS! Noteansvarlig or Admin in the resource's organization can invoke endpoints in this controller,
/// except rebuilding the organization's part index which requires Admin.
/// </summary>
[ApiController]
[Authorize(AuthPolicy.ManageMusic)]
[Produces("application/json")]
[ApiVersion("1.0", Deprecated = true)]
[ApiVersion("2.0")]
[IncludeOwnerIdsInV2]
public class PartsController(IMediator mediator, IAuthorizationService authorizationService, ActiveBandScope bandScope) : ControllerBase
{
    private static readonly string SupportedPartExpand = string.Join(", ", GetPartCollection.ODataCapabilities.Expand);

    /// <summary>
    /// Rebuild one organization's parts in the part index: the organization of the active band (<c>X-Band-Id</c>
    /// header), or the caller's only organization. Other organizations' parts are not touched and the index is never
    /// deleted. Changes to parts and aliases update the index themselves, so this is only needed after manual database
    /// changes or a failed index update. It can take a moment before the result shows up in searches.
    /// Requires Admin in that organization.
    /// </summary>
    /// <response code="204">Index was rebuilt successfully</response>
    /// <response code="400">The <c>X-Band-Id</c> header is missing and the caller is in several organizations</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Admin in the organization</response>
    /// <response code="404">The band is unknown or unreachable, or the caller has no organization</response>
    /// <response code="500">The search service is unavailable or rejected the rebuild</response>
    [Authorize(AuthPolicy.Admin)]
    [HttpPost("parts/index")]
    [ActiveBandHeader(ActiveBandHeaderEffect.PicksOrganizationToRebuild)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult> BuildPartIndex(CancellationToken cancellationToken)
    {
        var organizationId = bandScope.GetWriteOrganizationId();

        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(organizationId), TenantRoleRequirement.Admin, "parts/index") is { } denied)
            return denied;

        await mediator.Send(new BuildPartIndex(organizationId), cancellationToken);

        return NoContent();
    }

    /// <summary>
    /// Gets the parts of the active organization (<c>X-Band-Id</c> header, or the caller's only band), or of all the
    /// caller's organizations when there is none. OData filtering is supported, e.g. $filter=name eq 'partitur'.
    /// Use $expand=aliases to include the enabled aliases of each part.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="queryParams">The OData query paramateres specified</param>
    /// <response code="200">A list of accessible parts matching the query. Empty list if no matching results</response>
    /// <response code="400">If an unsupported $expand value is provided</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [HttpGet("parts")]
    [ActiveBandHeader(ActiveBandHeaderEffect.NarrowsToOrganization)]
    [ProducesResponseType<List<ApiPart>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ODataCapabilities<GetPartCollection>]
    public async Task<ActionResult<List<ApiPart>>> GetPartList([FromQuery] ODataQueryParams queryParams)
    {
        var unsupportedExpands = queryParams.Expand
            .Where(e => !GetPartCollection.ODataCapabilities.Expand.Contains(e, StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (unsupportedExpands.Count > 0)
            throw new InvalidQueryParametersError($"Unsupported $expand value(s): {string.Join(", ", unsupportedExpands)}. Supported values: {SupportedPartExpand}");

        var results = await mediator.Send(new GetPartCollection(queryParams));
        var apiModels = results.Select(p => new ApiPart(p));

        return apiModels.ToList();
    }

    /// <summary>
    /// Search for an indexable part. A part whose name or enabled alias equals the search term (ignoring case) is
    /// returned first; only when there is none is the best near match from the Part index returned.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="searchTerm">The search term to use when searching</param>
    /// <response code="200">The exact match, or else the best near match</response>
    /// <response code="400">The search term is missing, empty or only whitespace</response>
    /// <response code="404">Part not found, make sure part name is correct</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    /// <response code="500">The search service is unavailable or rejected the query</response>
    /// <param name="cancellationToken">Cancelled when the caller aborts the request</param>
    [HttpGet("parts/index")]
    [ProducesResponseType<ApiPart>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<ApiPart>> SearchForPartInIndex([DocumentedAsRequired] string searchTerm, CancellationToken cancellationToken)
    {
        // A missing, empty or whitespace-only query value binds as null.
        if (string.IsNullOrWhiteSpace(searchTerm))
            throw new InvalidQueryParametersError("The searchTerm query parameter is required and cannot be blank.");

        var part = await mediator.Send(new SearchForPart(searchTerm), cancellationToken);
        if (part == null) return NotFound();

        if (await AuthorizeManagePartAsync(part, searchTerm) is { } denied)
            return denied;

        return new ApiPart(part);
    }

    /// <summary>
    /// Add a new part.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="request">Details about the new part</param>
    /// <response code="200">Details about the newly created part</response>
    /// <response code="400">If provided input is invalid. Should include a body with ProplemDetails-formatted errors.</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [HttpPost("parts")]
    [ActiveBandHeader(ActiveBandHeaderEffect.PicksOrganization)]
    [ProducesResponseType<ApiPart>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiPart>> AddNewPart(PartRequest request)
    {
        // Parts are created in the active band's organization or the user's only one (see AddPart).
        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(bandScope.GetWriteOrganizationId()), TenantRoleRequirement.ManageMusic, "parts") is { } denied)
            return denied;

        var command = new AddPart(request.Name, request.SortOrder, request.Indexable ?? false, request.AlwaysDisplay ?? false, request.IsScore ?? false, request.InstrumentGroup);
        var part = await mediator.Send(command);

        if (part is null)
            return StatusCode(500); //newly created part not retrieved and error not detected, not very likely but an internal server error 

        return new ApiPart(part);
    }

    /// <summary>
    /// Gets details about part identified by <paramref name="partIdentifier"/>. 
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="partIdentifier">Identifier (name, alias or Guid) of the part</param>
    /// <response code="200">Part information including list of aliases</response>
    /// <response code="404">Part not found, make sure part name is correct</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [HttpGet("parts/{partIdentifier}")]
    [ProducesResponseType<ApiPart>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiPart>> GetPart(string partIdentifier)
    {
        var part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return NotFound(new ProblemDetails { Detail = $"Part '{partIdentifier}' was not found" });

        if (await AuthorizeManagePartAsync(part, partIdentifier) is { } denied)
            return denied;

        return new ApiPart(part);
    }

    /// <summary>
    /// Updates information about part identified by <paramref name="partIdentifier"/> PS! Provide all values, those not provided will be set to null.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="partIdentifier">Identifier (name, alias or Guid) of the part</param>
    /// <param name="request">Request body containing all properties</param>
    /// <response code="200">Updated part information including list of aliases</response>
    /// <response code="404">Part not found, make sure part name is correct</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [HttpPut("parts/{partIdentifier}")]
    [ProducesResponseType<ApiPart>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiPart>> UpdatePart(string partIdentifier, PartRequest request)
    {
        var part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return NotFound(new ProblemDetails { Detail = $"Part '{partIdentifier}' not found" });

        if (await AuthorizeManagePartAsync(part, partIdentifier) is { } denied)
            return denied;

        var command = new UpdatePart(part.Id, request.Name, request.SortOrder, request.Indexable.GetValueOrDefault(false), request.AlwaysDisplay ?? part.AlwaysDisplay, request.IsScore ?? part.IsScore, request.InstrumentGroup);
        await mediator.Send(command);

        part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return StatusCode(500); //newly created part not retrieved and error not detected, not very likely but an internal server error 

        return new ApiPart(part);
    }

    /// <summary>
    /// Deletes part identified by <paramref name="partIdentifier"/> permanently. 
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="partIdentifier">Identifier (name, alias or Guid) of the part. Case insensitive for part names.</param>
    /// <response code="204">Part and connected aliases are deleted</response>
    /// <response code="404">Part not found, make sure part name is correct</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [HttpDelete("parts/{partIdentifier}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> DeletePart(string partIdentifier)
    {
        var part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return NotFound(new ProblemDetails { Detail = $"Part '{partIdentifier}' was not found" });

        if (await AuthorizeManagePartAsync(part, partIdentifier) is { } denied)
            return denied;

        await mediator.Send(new DeletePart(part.Id));

        return NoContent();
    }

    /// <summary>
    /// Adds <paramref name="alias"/> to part identified by <paramref name="partIdentifier"/>.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="partIdentifier">Identifier (name, alias or Guid) of the part</param>
    /// <param name="alias">An alias the part is also known as</param>
    /// <response code="200">Updated part information including list of aliases</response>
    /// <response code="400">The alias is missing or blank</response>
    /// <response code="404">Part not found, make sure part name is correct</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [HttpPost("parts/{partIdentifier}/aliases")]
    [ProducesResponseType<ApiPart>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiPart>> AddAlias(string partIdentifier, [DocumentedAsRequired] string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            ModelState.AddModelError(nameof(alias), "Alias is required");
            return ValidationProblem(ModelState);
        }

        var part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return NotFound(new ProblemDetails { Detail = $"Part '{partIdentifier}' was not found" });

        if (await AuthorizeManagePartAsync(part, partIdentifier) is { } denied)
            return denied;

        try
        {
            await mediator.Send(new AddAliasToPart(part.Id, alias));
        }
        catch (AliasAlreadyAddedError error)
        {
            return Conflict(new ProblemDetails { Detail = error.Message });
        }

        part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return StatusCode(500); //newly created part not retrieved and error not detected, not very likely but an internal server error 

        return new ApiPart(part);
    }

    /// <summary>
    /// Delete <paramref name="alias"/> from part identified by <paramref name="partIdentifier"/>.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="partIdentifier">Identifier (name, alias or Guid) of the part</param>
    /// <param name="alias">An alias the part is also known as</param>
    /// <response code="200">Updated part information including list of aliases</response>
    /// <response code="404">Part not found, make sure part name is correct</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [HttpDelete("parts/{partIdentifier}/aliases/{alias}")]
    [ProducesResponseType<ApiPart>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiPart>> DeleteAliasFromPart(string partIdentifier, string alias)
    {
        var part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return NotFound(new ProblemDetails { Detail = $"Part '{partIdentifier}' was not found" });

        if (await AuthorizeManagePartAsync(part, partIdentifier) is { } denied)
            return denied;

        await mediator.Send(new RemoveAliasFromPart(part.Id, alias));

        part = await mediator.Send(new GetMusicPart(partIdentifier));

        if (part is null)
            return StatusCode(500); //newly created part not retrieved and error not detected, not very likely but an internal server error 

        return new ApiPart(part);
    }

    private Task<ActionResult?> AuthorizeManagePartAsync(Database.Entities.MusicPart part, string partIdentifier) =>
        this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(part.OrganizationId), TenantRoleRequirement.ManageMusic, $"parts/{partIdentifier}");
}
