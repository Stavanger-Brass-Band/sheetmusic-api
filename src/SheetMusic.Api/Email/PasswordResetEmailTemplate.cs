using System.Net;

namespace SheetMusic.Api.Email;

public record RenderedEmail(string Subject, string HtmlBody, string TextBody);

/// <summary>
/// Norwegian password reset e-mail. When <c>organizationName</c> is set (the user belongs to exactly one
/// organization) the text names it; otherwise neutral platform wording is used.
/// </summary>
public static class PasswordResetEmailTemplate
{
    public const string NeutralServiceName = "notearkivet";

    public static RenderedEmail Render(string displayName, string resetUrl, string? organizationName)
    {
        var hasOrganization = !string.IsNullOrWhiteSpace(organizationName);
        var subject = hasOrganization
            ? $"Tilbakestill passordet ditt for {organizationName}"
            : "Tilbakestill passordet ditt";

        return new RenderedEmail(
            subject,
            BuildHtmlBody(displayName, resetUrl, hasOrganization ? organizationName : null),
            BuildTextBody(displayName, resetUrl, hasOrganization ? organizationName : null));
    }

    private static string RequestSentence(string? serviceName) =>
        serviceName is null
            ? $"Vi har mottatt en forespørsel om å tilbakestille passordet ditt i {NeutralServiceName}."
            : $"Vi har mottatt en forespørsel om å tilbakestille passordet ditt i notearkivet til {serviceName}.";

    private static string BuildHtmlBody(string displayName, string resetUrl, string? organizationName)
    {
        var encodedName = WebUtility.HtmlEncode(displayName);
        var encodedUrl = WebUtility.HtmlEncode(resetUrl);
        var requestSentence = RequestSentence(organizationName is null ? null : WebUtility.HtmlEncode(organizationName));
        return $"""
            <html>
            <body style="font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 20px;">
              <h2>Tilbakestill passord</h2>
              <p>Hei {encodedName},</p>
              <p>{requestSentence} Klikk på knappen under for å velge et nytt passord.
                 Lenken er gyldig i <strong>1 time</strong>.</p>
              <p>
                <a href="{encodedUrl}"
                   style="background-color:#4CAF50;color:white;padding:14px 20px;text-decoration:none;border-radius:4px;display:inline-block;">
                  Tilbakestill passord
                </a>
              </p>
              <p>Eller kopier og lim inn denne lenken i nettleseren:</p>
              <p>{encodedUrl}</p>
              <p>Hvis du ikke har bedt om å tilbakestille passordet, kan du se bort fra denne e-posten.</p>
            </body>
            </html>
            """;
    }

    private static string BuildTextBody(string displayName, string resetUrl, string? organizationName) =>
        $"""
        Hei {displayName},

        {RequestSentence(organizationName)} Bruk lenken under for å velge et nytt passord.
        Lenken er gyldig i 1 time.

        {resetUrl}

        Hvis du ikke har bedt om å tilbakestille passordet, kan du se bort fra denne e-posten.
        """;
}
