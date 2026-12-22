using System.Net;

namespace SheetMusic.Api.Email;

/// <summary>Norwegian invitation to set a password and take up the Admin role of an organization.</summary>
public static class AdminInvitationEmailTemplate
{
    public static RenderedEmail Render(string displayName, string resetUrl, string organizationName) =>
        new($"Du er invitert som administrator for {organizationName}",
            BuildHtmlBody(displayName, resetUrl, organizationName),
            BuildTextBody(displayName, resetUrl, organizationName));

    private static string BuildHtmlBody(string displayName, string resetUrl, string organizationName)
    {
        var encodedName = WebUtility.HtmlEncode(displayName);
        var encodedUrl = WebUtility.HtmlEncode(resetUrl);
        var encodedOrganization = WebUtility.HtmlEncode(organizationName);
        return $"""
            <html>
            <body style="font-family: Arial, sans-serif; max-width: 600px; margin: 0 auto; padding: 20px;">
              <h2>Velkommen til notearkivet</h2>
              <p>Hei {encodedName},</p>
              <p>Du er invitert som administrator for notearkivet til {encodedOrganization}. Klikk på knappen under
                 for å velge et passord. Deretter kan du logge inn med denne e-postadressen.</p>
              <p>
                <a href="{encodedUrl}"
                   style="background-color:#4CAF50;color:white;padding:14px 20px;text-decoration:none;border-radius:4px;display:inline-block;">
                  Velg passord
                </a>
              </p>
              <p>Eller kopier og lim inn denne lenken i nettleseren:</p>
              <p>{encodedUrl}</p>
              <p>Lenken er gyldig i <strong>1 time</strong>. Har den utløpt, kan du be om en ny med «Glemt passord»
                 på innloggingssiden.</p>
              <p>Hvis du ikke venter denne invitasjonen, kan du se bort fra e-posten.</p>
            </body>
            </html>
            """;
    }

    private static string BuildTextBody(string displayName, string resetUrl, string organizationName) =>
        $"""
        Hei {displayName},

        Du er invitert som administrator for notearkivet til {organizationName}. Bruk lenken under for å velge et
        passord. Deretter kan du logge inn med denne e-postadressen.

        {resetUrl}

        Lenken er gyldig i 1 time. Har den utløpt, kan du be om en ny med «Glemt passord» på innloggingssiden.

        Hvis du ikke venter denne invitasjonen, kan du se bort fra e-posten.
        """;
}
