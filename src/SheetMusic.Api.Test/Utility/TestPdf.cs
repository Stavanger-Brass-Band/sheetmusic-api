using PdfSharp.Pdf;
using System.IO;

namespace SheetMusic.Api.Test.Utility;

public static class TestPdf
{
    public static byte[] Create(int pageCount = 1, string? ownerPassword = null, string? userPassword = null)
    {
        using var document = new PdfDocument();
        for (var page = 0; page < pageCount; page++)
            document.AddPage();

        if (ownerPassword is not null)
            document.SecuritySettings.OwnerPassword = ownerPassword;
        if (userPassword is not null)
            document.SecuritySettings.UserPassword = userPassword;

        using var content = new MemoryStream();
        document.Save(content, false);
        return content.ToArray();
    }
}
