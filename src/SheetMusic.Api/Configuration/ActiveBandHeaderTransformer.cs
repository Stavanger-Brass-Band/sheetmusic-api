using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SheetMusic.Api.Users.Authorization;
using System;
using System.Linq;

namespace SheetMusic.Api.Configuration;

/// <summary>
/// The <c>X-Band-Id</c> header is read by <see cref="ActiveBandScope"/> rather than bound to an action parameter, so
/// the native OpenAPI generator cannot see it. This transformer documents it on actions marked with
/// <see cref="ActiveBandHeaderAttribute"/>.
/// </summary>
public class ActiveBandHeaderTransformer : IOpenApiOperationTransformer
{
    private const string UuidFormat = "uuid";
    private const string UnknownBand = "An unknown, malformed or unreachable band gives 404.";
    private const string ListFallback = "Without the header, a user with one band gets that band, and a user with several (or no) bands gets no narrowing.";
    private const string BandFallback =
        "Without the header, the first of these that applies is used: the user's only band; the only band the user is a direct member of; " +
        "for a user in a single organization and with no direct band membership, that organization's first band by sort order. " +
        "Otherwise the header is required (400). A user with no band gets 404.";

    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var attribute = context.Description.ActionDescriptor.EndpointMetadata.OfType<ActiveBandHeaderAttribute>().FirstOrDefault();

        if (attribute is null)
            return Task.CompletedTask;

        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = ActiveBandScope.HeaderName,
            In = ParameterLocation.Header,
            Required = false,
            Description = Describe(attribute.Effect),
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = UuidFormat }
        });

        return Task.CompletedTask;
    }

    private static string Describe(ActiveBandHeaderEffect effect) => effect switch
    {
        ActiveBandHeaderEffect.NarrowsToOrganization =>
            $"Active band. Narrows the list to the catalog of the band's organization. {ListFallback} {UnknownBand}",
        ActiveBandHeaderEffect.NarrowsToBand =>
            $"Active band. Narrows the list to that band. {ListFallback} {UnknownBand}",
        ActiveBandHeaderEffect.NarrowsUsers =>
            "Active band. Narrows the list to users with a role in that band or an organization-wide role in its organization; " +
            $"the list is empty if the caller does not administer that organization. {ListFallback} {UnknownBand}",
        ActiveBandHeaderEffect.PicksOrganization =>
            "Active band. The new item is created in the band's organization. Without the header, the user's only organization is used; " +
            $"a user in several organizations must send it (400), and a user in none gets 404. {UnknownBand}",
        ActiveBandHeaderEffect.PicksOrganizationToRebuild =>
            "Active band. The part index of the band's organization is rebuilt. Without the header, the user's only organization is used; " +
            $"a user in several organizations must send it (400), and a user in none gets 404. {UnknownBand}",
        ActiveBandHeaderEffect.PicksBand =>
            $"Active band. Picks the band that is written to. {BandFallback} {UnknownBand}",
        ActiveBandHeaderEffect.PicksBandUnlessBandIdQuery =>
            $"Active band. Ignored when the bandId query parameter is given; otherwise picks the band that is written to. {BandFallback} {UnknownBand}",
        _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, null)
    };
}
