using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Sets.Errors;

/// <summary>
/// Thrown when an uploaded score or part cannot be opened as a PDF.
/// </summary>
public sealed class InvalidPartsPdfError(Exception innerException, string? fileName = null)
    : ExceptionBase(fileName is null ? "The uploaded file is not a valid PDF." : $"The file '{fileName}' is not a valid PDF.", innerException)
{
    /// <inheritdoc />
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}