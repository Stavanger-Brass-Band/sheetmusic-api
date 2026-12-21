using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace SheetMusic.Api.Organizations.RequestModels;

public sealed class OrganizationLogoUploadRequest
{
    /// <summary>The logo image: PNG, JPEG or WebP, at most 1 MB.</summary>
    public IFormFile File { get; set; } = null!;

    public sealed class Validator : AbstractValidator<OrganizationLogoUploadRequest>
    {
        public Validator()
        {
            RuleFor(request => request.File).NotNull().WithMessage("A logo file is required");
        }
    }
}
