using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Configuration;
using SheetMusic.Api.Configuration;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SheetMusic.Api.Search;

public class IndexAdminService(SearchIndexClient searchIndexClient, IConfiguration config) : IIndexAdminService
{
    private const string KeyField = "id";
    private const int BatchSize = 1000;

    // Without this, documents the service rejects are only reported in the response.
    private static readonly IndexDocumentsOptions ThrowOnAnyError = new() { ThrowOnAnyError = true };

    public async Task EnsureIndexAsync<T>()
    {
        var fieldBuilder = new FieldBuilder();
        var searchFields = fieldBuilder.Build(typeof(T));

        var definition = new SearchIndex(GetIndexName<T>(), searchFields);
        await searchIndexClient.CreateOrUpdateIndexAsync(definition);
    }

    public async Task FillIndexAsync<T>(IEnumerable<T> items)
    {
        var client = GetQueryClient<T>();
        foreach (var batch in items.Chunk(BatchSize))
            await client.UploadDocumentsAsync(batch, ThrowOnAnyError);
    }

    public async Task RemoveFromIndexAsync<T>(IEnumerable<string> keys)
    {
        var client = GetQueryClient<T>();
        foreach (var batch in keys.Chunk(BatchSize))
            await client.DeleteDocumentsAsync(KeyField, batch, ThrowOnAnyError);
    }

    public async Task<IReadOnlyList<string>> GetDocumentKeysAsync<T>(string filter)
    {
        var client = GetQueryClient<T>();
        var keys = new List<string>();
        int pageCount;

        // The service returns at most 1000 documents per request, so page until a page is not full.
        do
        {
            var options = new SearchOptions { Filter = filter, Size = BatchSize, Skip = keys.Count, Select = { KeyField } };
            var response = await client.SearchAsync<SearchDocument>("*", options);
            pageCount = 0;

            await foreach (var result in response.Value.GetResultsAsync())
            {
                keys.Add(result.Document.GetString(KeyField));
                pageCount++;
            }
        }
        while (pageCount >= BatchSize);

        return keys;
    }

    public SearchClient GetQueryClient<T>()
    {
        return searchIndexClient.GetSearchClient(GetIndexName<T>());
    }

    /// <summary>
    /// Resolves the physical index name for <typeparamref name="T"/>, optionally prefixed by
    /// <see cref="ConfigKeys.SearchIndexPrefix"/> so test and prod can share a single Free-tier
    /// search service without sharing documents. With no
    /// prefix configured this returns the historical unprefixed name unchanged.
    /// </summary>
    private string GetIndexName<T>()
    {
        var baseName = typeof(T).Name.ToLower();
        var prefix = config[ConfigKeys.SearchIndexPrefix];
        return string.IsNullOrWhiteSpace(prefix) ? baseName : $"{prefix}-{baseName}";
    }
}
