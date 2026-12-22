using PdfSharp.Pdf;
using System;
using System.IO;

namespace SheetMusic.Api.Test.Utility;

public static class TestPdf
{
    public static byte[] Create(int pageCount = 1, string? ownerPassword = null, string? userPassword = null, int paddingBytes = 0)
    {
        using var document = new PdfDocument();
        for (var page = 0; page < pageCount; page++)
            document.AddPage();

        if (paddingBytes > 0)
        {
            var bytes = new byte[paddingBytes];
            Random.Shared.NextBytes(bytes);
            var padding = new PdfDictionary(document);
            padding.CreateStream(bytes);
            document.Internals.AddObject(padding);
            // Unreferenced objects are dropped on save.
            document.Internals.Catalog.Elements["/Padding"] = padding.Reference;
        }

        if (ownerPassword is not null)
            document.SecuritySettings.OwnerPassword = ownerPassword;
        if (userPassword is not null)
            document.SecuritySettings.UserPassword = userPassword;

        using var content = new MemoryStream();
        document.Save(content, false);
        return content.ToArray();
    }
}
