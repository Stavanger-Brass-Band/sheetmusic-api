using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using System;
using System.Threading.Tasks;
using Testcontainers.MsSql;
using Xunit;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>
/// Spins up a real SQL Server container (via Testcontainers) shared across every test in the "SqlServer"
/// collection, so raw-SQL migrations can be exercised against the engine they run on in production instead of
/// the in-memory provider used by the API tests (#493). Requires Docker, like <see cref="AzuriteFixture"/>.
/// </summary>
public class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-CU14-ubuntu-22.04").Build();

    /// <summary>
    /// Creates a context for a new, uniquely named database on the shared server, so every test starts from an
    /// empty database. <c>MigrateAsync</c> creates the database on first use.
    /// </summary>
    public SheetMusicContext CreateContextForNewDatabase()
    {
        var connectionString = new SqlConnectionStringBuilder(container.GetConnectionString())
        {
            InitialCatalog = $"sheetmusic_{Guid.NewGuid():N}"
        }.ConnectionString;

        return new SheetMusicContext(new DbContextOptionsBuilder<SheetMusicContext>().UseSqlServer(connectionString).Options);
    }

    public Task InitializeAsync() => container.StartAsync();

    public Task DisposeAsync() => container.DisposeAsync().AsTask();
}
