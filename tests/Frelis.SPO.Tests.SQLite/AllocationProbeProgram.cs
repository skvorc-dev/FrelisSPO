using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Tests.SQLite;

// The test assembly also runs as an executable for tests that need a separate process.
internal static class AllocationProbeProgram
{
    internal const string GetByKey = "--measure-get-by-key-allocation";
    internal const string HoldFileWrite = "--hold-file-write";
    internal const string WriteHeld = "write-held";
    internal const string ReleaseWrite = "release-write";

    public static int Main(string[] args)
    {
        if (args is [GetByKey])
            Console.WriteLine(SweepRestAllocationTests.MeasureStoredRowAllocation().ToString(CultureInfo.InvariantCulture));
        else if (args is [HoldFileWrite, var path])
            return HoldWrite(path);
        return 0;
    }

    private static int HoldWrite(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 2,
        }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """UPDATE "Person" SET "Name" = 'uncommitted' WHERE "Name" = 'stored'""";
        if (update.ExecuteNonQuery() != 1)
            return 2;

        Console.WriteLine(WriteHeld);
        Console.Out.Flush();
        // Keep the timeout independent of the blocking console reader.
        var release = Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        transaction.Rollback();
        return release == ReleaseWrite ? 0 : 3;
    }
}
