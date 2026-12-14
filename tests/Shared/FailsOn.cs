using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TvTracker.Tests;

/// <summary>
/// Fails every command whose text has <paramref name="sql"/> in it, with an <see cref="InvalidOperationException"/>:
/// how a test cuts short work made of set-based updates and deletes, which <see cref="BeforeSave"/> never sees.
/// </summary>
public sealed class FailsOn(string sql) : DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default) =>
        command.CommandText.Contains(sql, StringComparison.Ordinal)
            ? throw new InvalidOperationException("Cut short.")
            : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
}
