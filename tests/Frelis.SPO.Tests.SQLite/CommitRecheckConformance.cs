using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security re-check inside the commit on SQLite (card P1.F14.5).
public sealed class CommitRecheckTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.CommitRecheckTests(fixture), IClassFixture<SqliteFixture>
{
    private readonly AsyncLocal<TaskCompletionSource?> activeCommit = new();

    protected override ISpoProvider CreateCommitProvider() => new SqliteProvider(options => options.OnConnectionOpened(connection =>
        SQLitePCL.raw.sqlite3_trace(connection.Handle, (_, sql) =>
        {
            if (sql.utf8_to_string().StartsWith("BEGIN IMMEDIATE", StringComparison.OrdinalIgnoreCase))
                activeCommit.Value?.TrySetResult();
        }, null)));

    protected override (Task Commit, Task Started) StartCommit(ISpoObjectSpace space)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commit = Task.Run(async () =>
        {
            activeCommit.Value = started;
            try
            {
                await space.CommitChangesAsync();
            }
            finally
            {
                activeCommit.Value = null;
            }
        });
        return (commit, started.Task);
    }
}
