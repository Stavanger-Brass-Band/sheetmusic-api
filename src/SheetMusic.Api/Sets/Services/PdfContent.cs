using PdfSharp.Pdf.IO;
using SheetMusic.Api.Sets.Errors;

namespace SheetMusic.Api.Sets.Services;

/// <summary>
/// Guards the part content that is about to be stored.
/// </summary>
public static class PdfContent
{
    /// <summary>
    /// Buffers <paramref name="source"/> and returns it, rewound, if it is a PDF with at least one page.
    /// </summary>
    /// <exception cref="InvalidPartsPdfError">The content is empty or not a PDF.</exception>
    public static async Task<MemoryStream> ReadValidatedAsync(Stream source, CancellationToken cancellationToken, string? fileName = null)
    {
        var content = new MemoryStream();
        await source.CopyToAsync(content, cancellationToken);

        try
        {
            using var document = PdfReader.Open(new MemoryStream(content.ToArray()), PdfDocumentOpenMode.Import);
            if (document.PageCount == 0)
                throw new InvalidDataException("The PDF has no pages.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new InvalidPartsPdfError(error, fileName);
        }

        content.Position = 0;
        return content;
    }
}
