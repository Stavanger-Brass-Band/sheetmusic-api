using SheetMusic.Api.Organizations.Errors;

namespace SheetMusic.Api.Organizations;

/// <summary>Accepted organization logo formats, detected from the file signature rather than the client's content type.</summary>
public static class OrganizationLogoFormat
{
    public const int MaxFileSize = 1024 * 1024;

    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string WebP = "image/webp";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = Png,
        [".jpg"] = Jpeg,
        [".webp"] = WebP
    };

    /// <summary>Reads <paramref name="source"/> into memory and returns it together with the file extension for its format.</summary>
    /// <exception cref="InvalidOrganizationLogoError">The file is empty, too large or not PNG, JPEG or WebP.</exception>
    public static async Task<(MemoryStream Content, string Extension)> ReadAsync(Stream source, CancellationToken cancellationToken)
    {
        var content = new MemoryStream();
        await source.CopyToAsync(content, cancellationToken);
        if (content.Length == 0)
            throw new InvalidOrganizationLogoError("A non-empty logo file is required");
        if (content.Length > MaxFileSize)
            throw new InvalidOrganizationLogoError($"The logo must be at most {MaxFileSize} bytes");

        var header = content.GetBuffer().AsSpan(0, (int)Math.Min(content.Length, 12));
        var extension = DetectExtension(header)
            ?? throw new InvalidOrganizationLogoError("The logo must be a PNG, JPEG or WebP image");

        content.Position = 0;
        return (content, extension);
    }

    public static string GetContentType(string blobName) =>
        ContentTypes.TryGetValue(Path.GetExtension(blobName), out var contentType) ? contentType : "application/octet-stream";

    private static string? DetectExtension(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return ".png";
        if (header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return ".jpg";
        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8))
            return ".webp";
        return null;
    }
}
