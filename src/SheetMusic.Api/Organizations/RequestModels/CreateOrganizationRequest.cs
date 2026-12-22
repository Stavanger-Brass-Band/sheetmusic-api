using FluentValidation;
using SheetMusic.Api.Configuration;

namespace SheetMusic.Api.Organizations.RequestModels;

public class CreateOrganizationRequest
{
    /// <summary>The organization's full name, e.g. "Stavanger Brass Band".</summary>
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    /// <summary>The organization's short name, e.g. "SBB".</summary>
    [DocumentedAsRequired]
    public string ShortName { get; set; } = null!;

    /// <summary>Unique, URL-friendly identifier: lowercase letters, digits and hyphens, e.g. "sbb".</summary>
    [DocumentedAsRequired]
    public string Slug { get; set; } = null!;

    public class Validator : AbstractValidator<CreateOrganizationRequest>
    {
        public Validator()
        {
            RuleFor(r => r.Name).NotEmpty().MaximumLength(200);
            RuleFor(r => r.ShortName).NotEmpty().MaximumLength(50);
            RuleFor(r => r.Slug)
                .NotEmpty()
                .MaximumLength(100)
                .Matches("^[a-z0-9]+(-[a-z0-9]+)*$")
                .WithMessage("Slug may only contain lowercase letters, digits and single hyphens between them.");
        }
    }
}
