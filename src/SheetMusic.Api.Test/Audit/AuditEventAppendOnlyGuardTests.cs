using FluentAssertions;
using SheetMusic.Api.Test.Database;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace SheetMusic.Api.Test.Audit;

/// <summary>
/// The audit log is append-only (#683). <c>SheetMusicContext</c> rejects tracked updates and deletes; bulk and raw
/// SQL bypass that, so files that use <c>AuditEvents</c> may not contain them. See <c>docs/audit-log.md</c>.
/// </summary>
public partial class AuditEventAppendOnlyGuardTests
{
    // Only the retention purge belongs here.
    private static readonly string[] ApprovedFiles = ["Audit/AuditRetentionPurge.cs"];

    [GeneratedRegex(@"\bAuditEvents\b|Set<AuditEvent>")]
    private static partial Regex AuditEventsUse();

    [GeneratedRegex(@"\b(ExecuteDelete|ExecuteUpdate|ExecuteSql)\w*\s*(<[^>]*>)?\s*\(")]
    private static partial Regex BulkStatement();

    [Fact]
    public void BulkStatements_ShouldNotBeUsedOnAuditEvents()
    {
        var apiSourceRoot = IgnoreQueryFiltersGuardTests.FindApiSourceRoot();

        var filesUsingAuditEvents = Directory.EnumerateFiles(apiSourceRoot, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(apiSourceRoot, path).Replace('\\', '/'))
            .Where(path => path.Split('/')[0] is not ("bin" or "obj" or "Migrations"))
            .Select(path => (Path: path, Source: File.ReadAllText(Path.Combine(apiSourceRoot, path))))
            .Where(file => AuditEventsUse().IsMatch(file.Source))
            .ToList();

        filesUsingAuditEvents.Should().NotBeEmpty("otherwise the scan is looking in the wrong place");
        filesUsingAuditEvents.Where(file => BulkStatement().IsMatch(file.Source)).Select(file => file.Path)
            .Should().BeSubsetOf(ApprovedFiles);
    }
}
