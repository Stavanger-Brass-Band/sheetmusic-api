using Asp.Versioning.ApiExplorer;
using FluentValidation;
using FluentValidation.AspNetCore;
using MediatR;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using SheetMusic.Api.Audit;
using SheetMusic.Api.BlobStorage;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Database;
using SheetMusic.Api.Database.Entities;
using SheetMusic.Api.Errors;
using SheetMusic.Api.Search;
using SheetMusic.Api.Sets.Services;
using SheetMusic.Api.Users.Services;
using System.Linq;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddAzureChatCompletionsClient("chat").AddChatClient();

builder.Services.AddDbContext<SheetMusicContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("SheetMusicContext"), sqlOptions =>
        // General resiliency against transient connection failures (timeouts, throttling) - not tied to
        // any specific diagnosis, EF Core just retries these instead of failing the first request.
        sqlOptions.EnableRetryOnFailure(maxRetryCount: 5, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null)));

builder.Services.AddIdentity<ApplicationUser, IdentityRole<Guid>>(options =>
    {
        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireNonAlphanumeric = false;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.User.RequireUniqueEmail = true;
    })
    .AddEntityFrameworkStores<SheetMusicContext>()
    .AddDefaultTokenProviders();

builder.Services.Configure<DataProtectionTokenProviderOptions>(options =>
    options.TokenLifespan = TimeSpan.FromHours(1));

builder.Services.AddSheetMusicEmailSender(builder.Configuration);

builder.Services.Configure<FormOptions>(x =>
{
    x.ValueLengthLimit = int.MaxValue;
    x.MultipartBodyLengthLimit = int.MaxValue;
});

builder.Services.AddSheetMusicSecurity(builder.Configuration, builder.Environment);
builder.Services.AddSheetMusicVersioning();
builder.Services.AddSheetMusicOpenApi();
builder.Services.AddSheetMusicRateLimiting(builder.Configuration);

// Resolves the emulator-connection-string case (local Azurite via Aspire's RunAsEmulator) and the
// published service-endpoint-URI-plus-managed-identity case transparently, so BlobClient never has to
// know which one it's running under. See BlobStorage/BlobClient.cs.
builder.AddAzureBlobServiceClient("blobs");
// Role-based access (issue #246): Aspire provisions the Search resource with local (key) auth disabled
// by default, so this resolves credentials via managed identity/DefaultAzureCredential instead of an
// admin key - see IndexAdminService, which no longer has a Search:AdminKey to manage.
builder.AddAzureSearchClient("search");
builder.Services.AddSingleton<IBlobClient, SheetMusic.Api.BlobStorage.BlobClient>();
builder.Services.AddSingleton<ProfilePictureProcessor>();
builder.Services.AddSingleton<IIndexAdminService, IndexAdminService>();
builder.Services.AddScoped<SheetMusic.Api.Parts.PartIndexUpdater>();

// See AddSheetMusicDataProtection for why the key ring is persisted to blob storage rather than the
// local filesystem (issue #235). Must run after AddAzureBlobServiceClient above, since it resolves the
// BlobServiceClient from the services registered so far.
builder.Services.AddSheetMusicDataProtection("SheetMusic.Api", builder.Configuration);

builder.Services.AddMediatR(config => config.RegisterServicesFromAssemblyContaining<Program>());

builder.Services.AddHealthChecks();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<SheetMusicAgent>();
builder.Services.AddSingleton<IPdfPartNameExtractor>(services => services.GetRequiredService<SheetMusicAgent>());
builder.Services.AddSingleton<IPdfSetMetadataExtractor>(services => services.GetRequiredService<SheetMusicAgent>());
builder.Services.AddSingleton<IPdfPageHeaderRecognizer, AzureDocumentIntelligencePageHeaderRecognizer>();
builder.Services.AddSingleton<PdfPartSplitter>();
builder.Services.AddScoped<PdfPartsImportService>();

builder.Services.AddFluentValidationAutoValidation().AddFluentValidationClientsideAdapters();
builder.Services.AddValidatorsFromAssemblyContaining<Program>();

var app = builder.Build();

// A dedicated migration entry point, invoked as `dotnet SheetMusic.Api.dll --migrate` from a deploy-time
// job built from this same image, rather than running as part of every application start. Exits with a
// non-zero code on failure so the invoking job/pipeline can detect it.
if (args.Any(a => string.Equals(a, "--migrate", StringComparison.OrdinalIgnoreCase)))
{
    var migrationExitCode = await MigrationRunner.RunAsAppEntryPointAsync(app.Services);
    Environment.Exit(migrationExitCode);
}

// One-off note blob layout migration (#510), run from the same image as the migration job:
// `dotnet SheetMusic.Api.dll --copy-note-blobs`. Safe to re-run; see BlobStorage/NoteBlobCopyJob.cs.
if (args.Any(a => string.Equals(a, NoteBlobCopyJob.CommandLineSwitch, StringComparison.OrdinalIgnoreCase)))
{
    var copyExitCode = await NoteBlobCopyJob.RunAsAppEntryPointAsync(app.Services);
    Environment.Exit(copyExitCode);
}

// Scheduled audit log retention job (#687), run from the same image: `dotnet SheetMusic.Api.dll
// --purge-audit-events`. See Audit/AuditRetentionPurge.cs.
if (args.Any(a => string.Equals(a, AuditRetentionPurge.CommandLineSwitch, StringComparison.OrdinalIgnoreCase)))
{
    var purgeExitCode = await AuditRetentionPurge.RunAsAppEntryPointAsync(app.Services);
    Environment.Exit(purgeExitCode);
}

if (MigrationRunner.ShouldRunOnStartup(builder.Configuration))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<SheetMusicContext>();
    await db.Database.MigrateAsync();

    if (app.Environment.IsDevelopment())
    {
        await DatabaseSeeder.SeedDevelopmentDataAsync(scope.ServiceProvider);
    }
}

// Before the error handler, so it sees the final status code of every refused request (#683).
app.UseMiddleware<RefusedRequestAuditMiddleware>();
app.UseMiddleware<ErrorHandlerMiddleware>();

// With ASPNETCORE_FORWARDEDHEADERS_ENABLED=true (set by Aspire on publish) ASP.NET Core already adds this
// middleware itself. A second pass would take the client IP from a value the client sent.
if (!string.Equals(app.Configuration["ForwardedHeaders_Enabled"], "true", StringComparison.OrdinalIgnoreCase))
{
    app.UseForwardedHeaders();
}

app.UseRouting();
// Before auth (documented ASP.NET Core ordering): otherwise a 401/403 short-circuits before reaching
// UseCors, so the response has no CORS headers and the browser reports a CORS error instead of the
// real auth failure.
app.UseCors("AllowMember");
app.UseAuthentication();
app.UseAuthorization();
app.UseHttpsRedirection();
app.UseRateLimiter();

var provider = app.Services.GetRequiredService<IApiVersionDescriptionProvider>();

app.MapOpenApi();

app.MapScalarApiReference(options =>
{
    options.Title = "SheetMusic API";
    options.AddDocuments(provider.ApiVersionDescriptions.Select(description => description.GroupName));

    // Preselects the oauth2 scheme (password flow against /token, see OAuthSecuritySchemeTransformer) so the
    // Authentication panel opens ready for a user to type their own username/password and try it out interactively.
    // Persisting the resulting token means it survives page reloads instead of being lost every refresh.
    options.AddPreferredSecuritySchemes("oauth2")
        .AddPasswordFlow("oauth2", flow => flow.ClientId = "sheetmusic-api")
        .EnablePersistentAuthentication();
});

app.MapControllers();

app.MapDefaultEndpoints();

app.Run();

/// <summary>
/// Exposes the top-level statement entry point as a public partial class so
/// <c>WebApplicationFactory&lt;Program&gt;</c> can boot this application for integration tests.
/// </summary>
public partial class Program;

