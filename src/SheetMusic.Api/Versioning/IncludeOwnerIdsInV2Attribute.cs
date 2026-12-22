using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SheetMusic.Api.Parts.ViewModels;
using SheetMusic.Api.Projects.ViewModels;
using SheetMusic.Api.Sets.ViewModels;
using SheetMusic.Api.Users.ViewModels;
using System;
using System.Collections;

namespace SheetMusic.Api.Versioning;

/// <summary>
/// Adds the owner ids (organizationId / bandId) to response models when the request targets API v2 or later.
/// v1 responses are left untouched, so their JSON shape stays byte-compatible for old clients.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IncludeOwnerIdsInV2Attribute : ResultFilterAttribute
{
    public override void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ObjectResult { Value: not null } result && (context.HttpContext.Features.Get<IApiVersioningFeature>()?.RequestedApiVersion?.MajorVersion ?? 1) >= 2)
            Apply(result.Value);
    }

    private static void Apply(object? value)
    {
        switch (value)
        {
            case ApiPart part:
                part.IncludeOwnerIds();
                break;
            case ApiCategory category:
                category.IncludeOwnerIds();
                break;
            case ApiProject project:
                project.IncludeOwnerIds();
                break;
            case ApiSet set:
                set.IncludeOwnerIds();
                set.Categories?.ForEach(c => c.IncludeOwnerIds());
                break;
            case ApiUserDetail user:
                Apply(user.Parts);
                break;
            case ApiMusician musician:
                Apply(musician.Parts);
                break;
            case string:
                break;
            case IEnumerable items:
                foreach (var item in items)
                    Apply(item);
                break;
        }
    }
}
