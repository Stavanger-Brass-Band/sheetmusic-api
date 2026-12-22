using SheetMusic.Api.Errors;
using System.Net;

namespace SheetMusic.Api.Sets.Errors;

/// <summary>
/// Thrown when an uploaded parts archive contains no part files.
/// </summary>
public sealed class EmptyPartsZipError() : ExceptionBase("The uploaded zip archive contains no files.")
{
    /// <inheritdoc />
    public override HttpStatusCode StatusCode => HttpStatusCode.BadRequest;
}
