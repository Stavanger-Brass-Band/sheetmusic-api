using Microsoft.EntityFrameworkCore;
using SheetMusic.Api.Database;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SheetMusic.Api.Users.Commands;

public static class RefreshTokenRevocation
{
    /// <summary>
    /// Signs the user out everywhere. Call it after a password or active-state write, in the same
    /// <see cref="SerializableTransactionExtensions.ExecuteSerializableAsync"/> operation, so both commit or neither does,
    /// and no login or rotation can add a token between this read and the commit.
    /// </summary>
    public static async Task RevokeRefreshTokensAsync(this SheetMusicContext db, Guid userId, CancellationToken cancellationToken)
    {
        var tokens = await db.RefreshTokens
            .Where(rt => rt.UserId == userId && rt.RevokedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var token in tokens)
            token.RevokedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
    }
}
