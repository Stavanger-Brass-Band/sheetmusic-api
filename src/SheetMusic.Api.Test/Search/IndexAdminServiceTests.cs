using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Models;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Moq;
using SheetMusic.Api.Configuration;
using SheetMusic.Api.Parts;
using SheetMusic.Api.Search;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SheetMusic.Api.Test.Search;

/// <summary>
/// Covers <see cref="IndexAdminService"/>'s index name resolution (issue #236): test and prod must be
/// able to share a single Free-tier Azure AI Search service without writing into each other's index.
/// </summary>
public class IndexAdminServiceTests
{
    [Fact]
    public void GetQueryClient_ResolvesUnprefixedIndexName_WhenPrefixIsNotConfigured()
    {
        var service = BuildService();

        service.GetQueryClient<PartIndex>().IndexName.Should().Be("partindex");
    }

    [Fact]
    public void GetQueryClient_ResolvesPrefixedIndexName_WhenPrefixIsConfigured()
    {
        var service = BuildService(indexPrefix: "test");

        service.GetQueryClient<PartIndex>().IndexName.Should().Be("test-partindex");
    }

    [Fact]
    public async Task GetDocumentKeysAsync_ShouldPageUntilAPageIsNotFull()
    {
        const string filter = "search.in(organizationId, 'a', ',')";
        var requests = new List<(string? Filter, int? Skip)>();
        var client = new Mock<SearchClient>();
        client.Setup(c => c.SearchAsync<SearchDocument>("*", It.IsAny<SearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, SearchOptions options, CancellationToken _) =>
            {
                requests.Add((options.Filter, options.Skip));
                var page = Enumerable.Range(options.Skip!.Value, Math.Min(options.Size!.Value, 1001 - options.Skip.Value))
                    .Select(i => SearchModelFactory.SearchResult(new SearchDocument { ["id"] = $"{i}" }, 1, null));
                return Response.FromValue(SearchModelFactory.SearchResults(page, null, null, null, Mock.Of<Response>()), Mock.Of<Response>());
            });

        var keys = await BuildService(client.Object).GetDocumentKeysAsync<PartIndex>(filter);

        keys.Should().HaveCount(1001).And.OnlyHaveUniqueItems();
        requests.Should().Equal((filter, 0), (filter, 1000));
    }

    [Fact]
    public async Task RemoveFromIndexAsync_ShouldSendBatches_AndThrowOnRejectedDocuments()
    {
        var batches = new List<int>();
        var client = new Mock<SearchClient>();
        client.Setup(c => c.DeleteDocumentsAsync("id", It.IsAny<IEnumerable<string>>(),
                It.Is<IndexDocumentsOptions>(o => o.ThrowOnAnyError), It.IsAny<CancellationToken>()))
            .Callback((string _, IEnumerable<string> keys, IndexDocumentsOptions _, CancellationToken _) => batches.Add(keys.Count()))
            .ReturnsAsync((Response<IndexDocumentsResult>)null!);

        await BuildService(client.Object).RemoveFromIndexAsync<PartIndex>(Enumerable.Range(0, 1001).Select(i => $"{i}"));

        batches.Should().Equal(1000, 1);
    }

    private static IndexAdminService BuildService(SearchClient searchClient)
    {
        var indexClient = new Mock<SearchIndexClient>();
        indexClient.Setup(c => c.GetSearchClient("partindex")).Returns(searchClient);
        return new IndexAdminService(indexClient.Object, new ConfigurationBuilder().Build());
    }

    private static IndexAdminService BuildService(string? indexPrefix = null)
    {
        var values = new Dictionary<string, string?>();

        if (indexPrefix is not null)
        {
            values[ConfigKeys.SearchIndexPrefix] = indexPrefix;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var searchIndexClient = new SearchIndexClient(new Uri("https://example.search.windows.net"), new AzureKeyCredential("test-admin-key"));
        return new IndexAdminService(searchIndexClient, configuration);
    }
}
