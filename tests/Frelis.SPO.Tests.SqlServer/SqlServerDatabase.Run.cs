using Frelis.SPO.Provider.SqlServer;
using Microsoft.Data.SqlClient;

namespace Frelis.SPO.Tests.SqlServer;

public sealed partial class SqlServerDatabase
{
    // Tests have fresh schemas, but SQL Server accounts for their catalog entries and cached metadata
    // per database. Retire a database once it has supplied this many schemas.
    private const int SchemasPerRunDatabase = 256;
    private static readonly object RunLock = new();
    private static readonly HashSet<string> OwnedDatabases = new(StringComparer.Ordinal);
    private static RunDatabase? _currentRun;
    private static bool _sweptLeftovers;

    static SqlServerDatabase() => AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanUpRunDatabases(bestEffort: true);

    private sealed class RunDatabase(string name)
    {
        public string Name { get; } = name;
        public int Issued { get; set; }
        public int Active { get; set; }
    }

    private static RunDatabase RentRunDatabase()
    {
        lock (RunLock)
        {
            if (!_sweptLeftovers)
            {
                DropLeftoverDatabases();
                _sweptLeftovers = true;
            }

            if (_currentRun is null)
            {
                var name = NewDatabaseName("run");
                CreateOwnedDatabase(name);
                _currentRun = new RunDatabase(name);
            }

            var run = _currentRun;
            run.Active++;
            if (++run.Issued == SchemasPerRunDatabase)
                _currentRun = null;
            return run;
        }
    }

    private static void ReturnRunDatabase(RunDatabase run)
    {
        lock (RunLock)
        {
            if (--run.Active != 0 || run.Issued != SchemasPerRunDatabase)
                return;
        }

        DropOwnedDatabase(run.Name);
    }

    private static void CreateOwnedDatabase(string name)
    {
        lock (RunLock)
            OwnedDatabases.Add(name);

        SqlServerDatabaseCreator.CreateIfMissing(ConnectionStringFor(name));
    }

    private static void DropOwnedDatabase(string name)
    {
        DropDatabase(name);
        lock (RunLock)
            OwnedDatabases.Remove(name);
    }

    internal static void CleanUpRunDatabases(bool bestEffort = false)
    {
        string[] names;
        lock (RunLock)
        {
            names = [.. OwnedDatabases];
            _currentRun = null;
        }

        var failures = new List<Exception>();
        foreach (var name in names)
        {
            try
            {
                DropOwnedDatabase(name);
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException)
            {
                failures.Add(ex);
            }
        }

        if (!bestEffort && failures.Count != 0)
            throw new AggregateException("SQL Server test run database cleanup failed.", failures);
    }
}
