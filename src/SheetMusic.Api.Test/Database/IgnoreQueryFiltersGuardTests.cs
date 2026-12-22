using FluentAssertions;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace SheetMusic.Api.Test.Database;

/// <summary>
/// The tenant query filters (#498) are the boundary between organizations, so bypassing them is only allowed on
/// the approved paths documented on <see cref="Api.Database.SheetMusicContext"/>. Adding a path means updating
/// both that comment and <see cref="ApprovedFiles"/>.
/// </summary>
public partial class IgnoreQueryFiltersGuardTests
{
    private static readonly string[] ApprovedFiles =
    [
        // Seeding: runs without a tenant.
        @"Database\DatabaseSeeder.cs",
        // Background job without an HTTP user (#510).
        @"BlobStorage\NoteBlobCopyJob.cs",
        // Background job: deletes expired audit events in every organization (#687).
        @"Audit\AuditRetentionPurge.cs",
        // Platform admin, who is not a member: emptiness check before deleting an organization (#589).
        @"Organizations\Commands\DeleteOrganization.cs",
        // Last-Admin guard: emptiness check that only decides a generic 409 (#602).
        @"Organizations\OrganizationAdmins.cs",
        // Hard delete: deletes the deleted user's musicians in every organization (#634, #651).
        @"Users\Commands\DeleteUser.cs",
        // Platform admin, who is not a member: listing and removing invalid part files (#637).
        @"Sets\Services\StoredPartFiles.cs",
        // Part deletion: usage check that sees links the caller can't, and only decides a generic 409 (#679).
        @"Parts\Commands\DeletePart.cs",
        @"Audit\Queries\GetPlatformAuditEvents.cs",
    ];

    [GeneratedRegex(@"\.\s*IgnoreQueryFilters\s*\(")]
    private static partial Regex IgnoreQueryFiltersCall();

    [Fact]
    public void IgnoreQueryFilters_ShouldOnlyBeUsedOnApprovedPaths()
    {
        var apiSourceRoot = FindApiSourceRoot();

        var filesUsingBypass = Directory.EnumerateFiles(apiSourceRoot, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(apiSourceRoot, path))
            .Where(path => !IsExcluded(path))
            .Where(path => IgnoreQueryFiltersCall().IsMatch(File.ReadAllText(Path.Combine(apiSourceRoot, path))))
            .Select(Normalize)
            .ToList();

        filesUsingBypass.Should().NotBeEmpty("the scan must find the approved usages, otherwise it is looking in the wrong place");
        filesUsingBypass.Should().BeSubsetOf(ApprovedFiles.Select(Normalize),
            "IgnoreQueryFilters bypasses tenant isolation; only the paths documented on SheetMusicContext may use it");
        ApprovedFiles.Select(Normalize).Should().BeSubsetOf(filesUsingBypass,
            "an approved path that no longer bypasses the filters should be removed from the allowlist");
    }

    private static bool IsExcluded(string relativePath)
    {
        var firstSegment = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return firstSegment is "bin" or "obj" or "Migrations";
    }

    private static string Normalize(string relativePath) => relativePath.Replace('\\', '/');

    internal static string FindApiSourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "SheetMusic.Api");
            if (File.Exists(Path.Combine(candidate, "SheetMusic.Api.csproj")))
                return candidate;

            candidate = Path.Combine(directory.FullName, "src", "SheetMusic.Api");
            if (File.Exists(Path.Combine(candidate, "SheetMusic.Api.csproj")))
                return candidate;
        }

        throw new DirectoryNotFoundException($"Could not find the SheetMusic.Api source folder above {AppContext.BaseDirectory}.");
    }
}
