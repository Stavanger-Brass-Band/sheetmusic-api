using SheetMusic.Api.Errors;
using System;
using System.Net;

namespace SheetMusic.Api.Sets.Errors;

/// <summary>
/// Thrown when an uploaded parts archive, or one of its entries, cannot be read as a zip.
/// </summary>
public sealed class InvalidPartsZipError(Exception innerException) : ExceptionBase("The uploaded file is not a valid zip archive.", innerException)
{
    /// <inheritdoc />
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}
