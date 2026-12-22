using Microsoft.EntityFrameworkCore;
using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Database;

public static class SerializableTransactionExtensions
{
    /// <summary>
    /// Runs a check-then-write <paramref name="operation"/> atomically. Serializable isolation keeps range locks on
    /// everything the operation reads until commit, so no other request can add rows matching its checks in between.
    /// A deadlock with such a request is retried by the execution strategy, which re-runs the checks. The operation
    /// must therefore do all its reads and its <c>SaveChangesAsync</c> itself, and have no other side effects.
    /// </summary>
    public static Task ExecuteSerializableAsync(this SheetMusicContext db, Func<Task> operation, CancellationToken cancellationToken)
    {
        // The in-memory provider used by tests has no transactions.
        if (!db.Database.IsRelational())
            return operation();

        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            await operation();
            await transaction.CommitAsync(cancellationToken);
        });
    }
}
