using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using SheetMusic.Api.Errors;
using System;
using System.IO;
using System.Threading.Tasks;

namespace SheetMusic.Api.Utilities;

public static class MultipartRequestHelper
{
    // Content-Type: multipart/form-data; boundary="----WebKitFormBoundarymx2fSWqWSd0OxQqq"
    // The spec at https://tools.ietf.org/html/rfc2046#section-5.1 states that 70 characters is a reasonable limit.
    public static string GetBoundary(MediaTypeHeaderValue contentType, int lengthLimit)
    {
        var boundary = HeaderUtilities.RemoveQuotes(contentType.Boundary).Value;

        if (string.IsNullOrWhiteSpace(boundary))
        {
            throw new MultipartFileError("Missing content-type boundary.");
        }

        if (boundary.Length > lengthLimit)
        {
            throw new MultipartFileError(
                $"Multipart boundary length limit {lengthLimit} exceeded.");
        }

        return boundary;
    }

    public static bool IsMultipartContentType(string contentType)
    {
        return !string.IsNullOrEmpty(contentType)
               && contentType.IndexOf("multipart/", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool HasFormDataContentDisposition(ContentDispositionHeaderValue contentDisposition)
    {
        // Content-Disposition: form-data; name="key";
        return contentDisposition != null
            && contentDisposition.DispositionType.Equals("form-data")
            && string.IsNullOrEmpty(contentDisposition.FileName.Value)
            && string.IsNullOrEmpty(contentDisposition.FileNameStar.Value);
    }

    public static bool HasFileContentDisposition(ContentDispositionHeaderValue contentDisposition)
    {
        // Content-Disposition: form-data; name="myfile1"; filename="Misc 002.jpg"
        return contentDisposition != null
            && contentDisposition.DispositionType.Equals("form-data")
            && (!string.IsNullOrEmpty(contentDisposition.FileName.Value)
                || !string.IsNullOrEmpty(contentDisposition.FileNameStar.Value));
    }

    public static async Task<Stream> ExtractSingleFileStreamFromRequestAsync(HttpRequest request)
    {
        if (!IsMultipartContentType(request.ContentType ?? ""))
            throw new MultipartFileError("Not a multipart request");

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var mediaType))
            throw new MultipartFileError("Invalid content type.");

        var boundary = GetBoundary(mediaType, FormOptions.DefaultMultipartBoundaryLengthLimit);
        var cancellationToken = request.HttpContext.RequestAborted;

        // Buffer the whole body before parsing it, so a truncated upload is rejected before any handler has
        // started storing the file. Transport errors surface here and are not mistaken for a malformed body.
        request.EnableBuffering();
        try
        {
            await request.Body.DrainAsync(cancellationToken);
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new RequestBodyTooLargeError(exception);
        }
        request.Body.Position = 0;

        MultipartSection? section;
        try
        {
            var reader = new MultipartReader(boundary, request.Body);

            // note: this is for a single file, you could also process multiple files
            section = await reader.ReadNextSectionAsync(cancellationToken);

            // Reading past the file verifies that every part is closed by a boundary.
            if (section != null)
                while (await reader.ReadNextSectionAsync(cancellationToken) != null) { }
        }
        // MultipartReader reports part headers that are malformed or over its limits as InvalidDataException.
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            throw new InvalidMultipartBodyError(exception);
        }

        if (section == null)
            throw new MultipartFileError("No sections in multipart defined");

        if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var contentDisposition))
            throw new MultipartFileError("No content disposition in multipart defined");

        var fileName = contentDisposition.FileNameStar.ToString();
        if (string.IsNullOrEmpty(fileName))
        {
            fileName = contentDisposition.FileName.ToString();
        }

        if (string.IsNullOrEmpty(fileName))
            throw new MultipartFileError("No filename defined.");

        section.Body.Position = 0;
        return section.Body;
    }
}
