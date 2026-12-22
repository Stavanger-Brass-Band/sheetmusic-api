using Azure.Search.Documents;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SheetMusic.Api.Search;

public interface IIndexAdminService
{
    /// <summary>Creates the index, or adds new fields to an existing one. Documents are kept.</summary>
    Task EnsureIndexAsync<T>();

    /// <summary>Uploads documents, replacing those with the same key. Throws if any of them fails.</summary>
    Task FillIndexAsync<T>(IEnumerable<T> items);

    /// <summary>Removes the documents with these <c>id</c> keys; unknown keys are ignored. Throws if any of them fails.</summary>
    Task RemoveFromIndexAsync<T>(IEnumerable<string> keys);

    /// <summary>The <c>id</c> keys of all documents matching the OData <paramref name="filter"/>.</summary>
    Task<IReadOnlyList<string>> GetDocumentKeysAsync<T>(string filter);

    SearchClient GetQueryClient<T>();
}
