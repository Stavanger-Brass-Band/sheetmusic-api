using Xunit;

namespace SheetMusic.Api.Test.Infrastructure.TestCollections;

[CollectionDefinition(Collections.SqlServer)]
public class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    // Shares one SQL Server container across every test that needs a real database engine.
}
