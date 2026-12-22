using FluentValidation;
using SheetMusic.Api.Configuration;

namespace SheetMusic.Api.Organizations.RequestModels;

public class UpdateOrganizationRequest
{
    /// <summary>The organization's full name, e.g. "Stavanger Brass Band".</summary>
    [DocumentedAsRequired]
    public string Name { get; set; } = null!;

    /// <summary>The organization's short name, e.g. "SBB".</summary>
    [DocumentedAsRequired]
    public string ShortName { get; set; } = null!;

    public class Validator : AbstractValidator<UpdateOrganizationRequest>
    {
        public Validator()
        {
            RuleFor(r => r.Name).NotEmpty().MaximumLength(200);
            RuleFor(r => r.ShortName).NotEmpty().MaximumLength(50);
        }
    }
}
