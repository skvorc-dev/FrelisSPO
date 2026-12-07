using System.Data;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Provider.SQLite;

/// <summary>
/// The connections this process has open on each database file through the SQLite provider. Closing any handle of a file drops every POSIX
/// lock the process holds on it, so a file with a counted connection must not be opened and closed beside SQLite.
/// </summary>
/// <remarks>
/// It does not know a connection the application opened and never gave to FrankenSPO, a handle the driver keeps pooled after its connection
/// closed (idle, it holds no lock outside WAL mode and exclusive locking mode), or the same file under another path. A connection that is
/// never closed stays counted, which only leaves the file's header to SQLite.
/// </remarks>
internal static class SqliteOpenFiles
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, int> Counts = new(StringComparer.Ordinal);

    /// <summary>
    /// Counts a connection about to open <paramref name="path"/>. <paramref name="check"/> runs first, only when no other is counted, and no
    /// other connection is counted until it returns, so none can lock the file while it runs. If it throws, nothing is counted.
    /// </summary>
    /// <returns>What <paramref name="check"/> returned; true when it did not run.</returns>
    public static bool Enter(string path, Func<string, bool>? check)
    {
        lock (Gate)
        {
            var count = Counts.GetValueOrDefault(path);
            var result = count > 0 || check is null || check(path);
            Counts[path] = count + 1;
            return result;
        }
    }

    /// <summary>Takes back one count of <paramref name="path"/>.</summary>
    public static void Leave(string path)
    {
        lock (Gate)
        {
            if (!Counts.TryGetValue(path, out var count))
                return;
            if (count > 1)
                Counts[path] = count - 1;
            else
                Counts.Remove(path);
        }
    }

    /// <summary>Keeps the count with the connection from now on; an open connection must be counted already.</summary>
    public static void Follow(SqliteConnection connection, string path) =>
        connection.StateChange += (_, change) =>
        {
            if (change.CurrentState == ConnectionState.Open)
                Enter(path, null);
            else if (change.CurrentState == ConnectionState.Closed)
                Leave(path);
        };
}
