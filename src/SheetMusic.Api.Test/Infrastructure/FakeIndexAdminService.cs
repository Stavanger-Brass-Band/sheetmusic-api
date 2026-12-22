using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using Moq;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Search;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>
/// In-memory fake of IIndexAdminService for integration tests.
/// Stores indexed documents (<see cref="PartIndexItems"/>) and returns a mocked <see cref="SearchClient"/>
/// whose SearchAsync performs a simple in-memory match over those documents. This allows tests to exercise
/// the full search flow - including the "match found" success path - through the real HTTP endpoints,
/// without depending on a real Azure AI Search service.
/// </summary>
public class FakeIndexAdminService : IIndexAdminService
{
    public ConcurrentBag<object> IndexedItems { get; } = new();

    /// <summary>The documents currently in the index, one per id.</summary>
    public List<PartIndex> PartIndexItems { get; } = new();
    public bool IndexEnsured { get; private set; }

    /// <summary>Every uploaded document, in order.</summary>
    public ConcurrentQueue<PartIndex> UploadedDocuments { get; } = new();

    /// <summary>The number of upload calls, to tell one batched upload from one per document.</summary>
    public int UploadCallCount { get; private set; }

    /// <summary>Every key a removal was requested for, in order.</summary>
    public ConcurrentQueue<string> RemovedKeys { get; } = new();

    /// <summary>When set, every upload and removal throws this, like an unavailable service.</summary>
    public Exception? UpdateFailure { get; set; }

    /// <summary>When set, every search throws this instead of matching, like an unavailable service.</summary>
    public Exception? SearchFailure { get; set; }

    public string? LastSearchText { get; private set; }

    public Task EnsureIndexAsync<T>()
    {
        IndexEnsured = true;
        return Task.CompletedTask;
    }

    public Task FillIndexAsync<T>(IEnumerable<T> items)
    {
        if (UpdateFailure is not null)
            throw UpdateFailure;

        UploadCallCount++;
        foreach (var item in items)
        {
            IndexedItems.Add(item!);
            if (item is PartIndex partIndex)
            {
                UploadedDocuments.Enqueue(partIndex);
                PartIndexItems.RemoveAll(existing => existing.Id == partIndex.Id);
                PartIndexItems.Add(partIndex);
            }
        }
        return Task.CompletedTask;
    }

    public Task RemoveFromIndexAsync<T>(IEnumerable<string> keys)
    {
        if (UpdateFailure is not null)
            throw UpdateFailure;

        foreach (var key in keys)
        {
            RemovedKeys.Enqueue(key);
            PartIndexItems.RemoveAll(existing => existing.Id == key);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> GetDocumentKeysAsync<T>(string filter)
    {
        var organizationIds = ParseOrganizationFilter(filter);

        return Task.FromResult<IReadOnlyList<string>>(PartIndexItems
            .Where(part => part.OrganizationId is not null && organizationIds.Contains(part.OrganizationId))
            .Select(part => part.Id)
            .ToList());
    }

    /// <summary>
    /// Returns a mocked <see cref="SearchClient"/> (real Azure SDK type, constructed via its public
    /// parameterless constructor - see https://learn.microsoft.com/azure/developer/azure-sdk/unit-testing-mocking
    /// for the pattern) whose SearchAsync&lt;T&gt; is stubbed to search <see cref="PartIndexItems"/> in-memory,
    /// using <see cref="SearchModelFactory"/> to build the response models.
    /// </summary>
    public SearchClient GetQueryClient<T>()
    {
        var mock = new Mock<SearchClient>();

        mock.Setup(c => c.SearchAsync<T>(It.IsAny<string>(), It.IsAny<SearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string searchText, SearchOptions options, CancellationToken _) =>
            {
                LastSearchText = searchText;
                return SearchFailure is null ? BuildSearchResponse<T>(searchText, options?.Filter) : throw SearchFailure;
            });

        return mock.Object;
    }

    private Response<SearchResults<T>> BuildSearchResponse<T>(string searchText, string? filter)
    {
        var matches = FindMatches<T>(searchText, filter);

        var searchResults = matches.Select(match => SearchModelFactory.SearchResult(match, score: 1.0, highlights: null));
        var page = SearchModelFactory.SearchResults(searchResults, (long?)matches.Count, facets: null, coverage: null, rawResponse: null!);

        return Response.FromValue(page, null!);
    }

    /// <summary>
    /// Mimics the fuzzy "AND" query built by <see cref="PartSearchQuery"/>: escaped words are joined with
    /// " AND " and a trailing "~" is appended to request a fuzzy match. Only <see cref="PartIndex"/> is
    /// supported today, matching against PartName and Aliases (both SearchableField in the real index).
    /// The only filter supported is the <c>search.in(organizationId, '...', ',')</c> built by <c>PartSearchFilter</c>;
    /// a missing or any other filter throws so a test can't silently bypass tenant filtering.
    /// </summary>
    private List<T> FindMatches<T>(string searchText, string? filter)
    {
        if (typeof(T) != typeof(PartIndex))
            return new List<T>();

        if (string.IsNullOrEmpty(filter))
            throw new InvalidOperationException("Part search without an organization filter would return every tenant's parts.");

        var organizationIds = ParseOrganizationFilter(filter);

        var terms = searchText
            .TrimEnd('~')
            .Split(" AND ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(term => Regex.Replace(term, @"\\(.)", "$1"))
            .ToArray();

        if (terms.Length == 0)
            return new List<T>();

        var matches = PartIndexItems.Where(part =>
            organizationIds.Contains(part.OrganizationId) &&
            terms.All(term => Contains(part.PartName, term) || part.Aliases.Any(alias => Contains(alias, term))));

        return matches.Cast<T>().ToList();
    }

    private static HashSet<string> ParseOrganizationFilter(string filter)
    {
        var match = Regex.Match(filter, @"^search\.in\(organizationId, '([^']*)', ','\)$");
        if (!match.Success)
            throw new NotSupportedException($"Unsupported filter: {filter}");
        return match.Groups[1].Value.Split(',').ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool Contains(string value, string term) =>
        value.Contains(term, StringComparison.OrdinalIgnoreCase);
}
