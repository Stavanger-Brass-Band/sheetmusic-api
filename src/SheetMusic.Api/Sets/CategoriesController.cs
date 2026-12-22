using MediatR;
using Microsoft.AspNetCore.Authorization;
using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using SheetMusic.Api.Versioning;
using SheetMusic.Api.Errors;
using SheetMusic.Api.OData.MVC;
using SheetMusic.Api.Sets.Commands;
using SheetMusic.Api.Sets.Queries;
using SheetMusic.Api.Sets.RequestModels;
using SheetMusic.Api.Sets.ViewModels;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Sets;

/// <summary>
/// This controller contains endpoints for managing Category resources.
/// Categories are used to tag sheet music sets.
///
/// PS! Creating, updating and deleting categories require Noteansvarlig or Administrator in the resource's organization.
/// </summary>
[Authorize]
[ApiController]
[Produces("application/json")]
[ApiVersion("1.0", Deprecated = true)]
[ApiVersion("2.0")]
[IncludeOwnerIdsInV2]
public class CategoriesController(IMediator mediator, IAuthorizationService authorizationService, ActiveBandScope bandScope) : ControllerBase
{
    /// <summary>
    /// Gets a list of all available categories. OData filtering is supported, e.g. $filter=name eq 'march'.
    /// </summary>
    /// <param name="queryParams">The OData query parameters specified</param>
    /// <response code="200">A list of categories matching filter, or all categories. Empty list if no matching results</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="400">If the OData query is invalid</response>
    /// <response code="404">The active band (X-Band-Id) was not found for the caller</response>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("categories")]
    public async Task<ActionResult<List<ApiCategory>>> GetCategoryList([FromQuery] ODataQueryParams queryParams)
    {
        var results = await mediator.Send(new GetCategoryCollection(queryParams));

        return results.Select(c => new ApiCategory(c)).ToList();
    }

    /// <summary>
    /// Gets details about the category identified by <paramref name="categoryIdentifier"/>.
    /// </summary>
    /// <param name="categoryIdentifier">A value uniquely identifying the category. Either guid or name</param>
    /// <response code="200">The category matching the identifier</response>
    /// <response code="404">Category not found</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [HttpGet("categories/{categoryIdentifier}")]
    public async Task<ActionResult<ApiCategory>> GetCategory(string categoryIdentifier)
    {
        var category = await mediator.Send(new GetCategory(categoryIdentifier));

        if (category is null)
            return NotFound(new ProblemDetails { Detail = $"Category '{categoryIdentifier}' was not found" });

        return new ApiCategory(category);
    }

    /// <summary>
    /// Adds a new category.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="request">Details about the new category</param>
    /// <response code="200">Details about the newly created category</response>
    /// <response code="400">If provided input is invalid. Should include a body with ProblemDetails-formatted errors.</response>
    /// <response code="409">A category with the same name already exists</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    /// <response code="404">The active band (X-Band-Id) was not found for the caller</response>
    [Authorize(AuthPolicy.ManageMusic)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPost("categories")]
    public async Task<ActionResult<ApiCategory>> AddNewCategory(CategoryRequest request)
    {
        // Categories are created in Stavanger Brass Band (see AddCategory).
        if (await this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(bandScope.GetWriteOrganizationId()), TenantRoleRequirement.ManageMusic, "categories") is { } denied)
            return denied;

        var category = await mediator.Send(new AddCategory(request.Name, request.Inactive ?? false));

        return new ApiCategory(category);
    }

    /// <summary>
    /// Updates the category identified by <paramref name="categoryIdentifier"/>.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="categoryIdentifier">A value uniquely identifying the category. Either guid or name</param>
    /// <param name="request">Updated details for the category</param>
    /// <response code="200">The updated category</response>
    /// <response code="404">Category not found</response>
    /// <response code="409">A different category with the same name already exists</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    /// <response code="400">If provided input is invalid. Should include a body with ProblemDetails-formatted errors.</response>
    [Authorize(AuthPolicy.ManageMusic)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpPut("categories/{categoryIdentifier}")]
    public async Task<ActionResult<ApiCategory>> UpdateCategory(string categoryIdentifier, CategoryRequest request)
    {
        var category = await mediator.Send(new GetCategory(categoryIdentifier));

        if (category is null)
            return NotFound(new ProblemDetails { Detail = $"Category '{categoryIdentifier}' was not found" });

        if (await AuthorizeManageCategoryAsync(category, categoryIdentifier) is { } denied)
            return denied;

        await mediator.Send(new UpdateCategory(category.Id, request));

        category = await mediator.Send(new GetCategory(category.Id.ToString()));

        if (category is null)
            throw new NotFoundError(categoryIdentifier, "Category was not found");

        return new ApiCategory(category);
    }

    /// <summary>
    /// Deletes the category identified by <paramref name="categoryIdentifier"/>.
    /// Requires Noteansvarlig or Administrator in the resource's organization.
    /// </summary>
    /// <param name="categoryIdentifier">A value uniquely identifying the category. Either guid or name</param>
    /// <response code="204">Category was deleted successfully</response>
    /// <response code="404">Category not found</response>
    /// <response code="409">Category is assigned to one or more sets and cannot be deleted</response>
    /// <response code="401">Authorization header (bearer token) is invalid</response>
    /// <response code="403">Forbidden. User is not Noteansvarlig or Administrator in the resource's organization</response>
    [Authorize(AuthPolicy.ManageMusic)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [HttpDelete("categories/{categoryIdentifier}")]
    public async Task<ActionResult> DeleteCategory(string categoryIdentifier)
    {
        var category = await mediator.Send(new GetCategory(categoryIdentifier));

        if (category is null)
            return NotFound(new ProblemDetails { Detail = $"Category '{categoryIdentifier}' was not found" });

        if (await AuthorizeManageCategoryAsync(category, categoryIdentifier) is { } denied)
            return denied;

        await mediator.Send(new DeleteCategory(category.Id));

        return NoContent();
    }

    private Task<ActionResult?> AuthorizeManageCategoryAsync(Database.Entities.Category category, string categoryIdentifier) =>
        this.AuthorizeTenantAsync(authorizationService, new OrganizationResource(category.OrganizationId), TenantRoleRequirement.ManageMusic, $"categories/{categoryIdentifier}");
}

