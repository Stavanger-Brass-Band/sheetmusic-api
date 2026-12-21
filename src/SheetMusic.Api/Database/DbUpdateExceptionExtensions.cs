using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace SheetMusic.Api.Database;

public static class DbUpdateExceptionExtensions
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    /// <summary>
    /// True when SQL Server rejected the save because of a unique index or constraint, e.g. a concurrent request
    /// that inserted the same per-organization key after this request's duplicate check (#534).
    /// </summary>
    public static bool IsUniqueViolation(this DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: UniqueIndexViolation or UniqueConstraintViolation };
}
