using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>
/// What a shipped single-computer application relies on in its database file (card P1.F9.11): crash-safe defaults, a typed error when
/// another copy of the application holds the write lock, and a typed error for a file that is not a database. Real temp files, no mocks.
/// </summary>
public sealed class SqliteFileSafetyTests : IDisposable
{
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(1); // the shortest wait a commit takes

    private readonly SqliteDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private static object? Pragma(SqliteConnection connection, string pragma)
    {
        using var command = connection.CreateCommand();
        command.CommandText = pragma;
        return command.ExecuteScalar();
    }

    private static SpoModel Model() => Build(new SqliteProvider());

    private static SpoModel Build(SqliteProvider provider) =>
        new SpoModelBuilder().AddModule<TransactionModule>().UseLockWait(ShortWait).Build(provider);

    private static void NewPerson(ISpoObjectSpace space, string name)
    {
        var created = space.CreateObject<Person>();
        created.Name = name;
        created.Joined = DateTimeOffset.UnixEpoch;
    }

    private long Rows() => Convert.ToInt64(_db.Scalar("SELECT count(*) FROM \"Person\""), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void DefaultsOfAFileDatabaseAreCrashSafe()
    {
        using var connection = new SqliteProvider().Open(_db.ConnectionString);
        Assert.Equal("wal", Pragma(connection, "PRAGMA journal_mode"));
        Assert.Equal(2L, Pragma(connection, "PRAGMA synchronous")); // FULL
        Assert.Equal(1L, Pragma(connection, "PRAGMA foreign_keys"));
        Assert.Equal(5000L, Pragma(connection, "PRAGMA busy_timeout"));
    }

    [Fact]
    public void TheSettingsApplyToTheConnectionsOfAnObjectSpace()
    {
        var model = Model();
        using var space = model.OpenObjectSpace(_db.ConnectionString);
        NewPerson(space, "ann");
        space.CommitChanges();

        Assert.Equal("wal", _db.Scalar("PRAGMA journal_mode"));
        using var raw = new SqliteProvider().Open(_db.ConnectionString);
        Assert.Equal(2L, Pragma(raw, "PRAGMA synchronous"));
    }

    [Fact]
    public void NormalSynchronousAndAShorterBusyTimeoutAreOptions()
    {
        var provider = new SqliteProvider(o =>
        {
            o.SynchronousMode = SqliteSynchronousMode.Normal;
            o.BusyTimeout = TimeSpan.FromMilliseconds(250);
        });
        using var connection = provider.Open(_db.ConnectionString);
        Assert.Equal(1L, Pragma(connection, "PRAGMA synchronous")); // NORMAL
        Assert.Equal(250L, Pragma(connection, "PRAGMA busy_timeout"));
        Assert.Equal("wal", Pragma(connection, "PRAGMA journal_mode")); // the journal is not an option: WAL stays
    }

    [Fact]
    public void ABadBusyTimeoutOrModeIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteProviderOptions().BusyTimeout = TimeSpan.FromMilliseconds(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteProviderOptions().SynchronousMode = (SqliteSynchronousMode)9);
    }

    [Fact]
    public void AMemoryDatabaseStillWorks()
    {
        var model = Model();
        using (var connection = new SqliteProvider().Open("Data Source=:memory:"))
        {
            Assert.Equal("memory", Pragma(connection, "PRAGMA journal_mode"));
            Assert.Equal(1L, Pragma(connection, "PRAGMA foreign_keys"));
        }

        using var space = model.OpenObjectSpace("Data Source=:memory:");
        NewPerson(space, "ann");
        space.CommitChanges();
        Assert.Equal(1, space.Query<Person>().Count());
    }

    [Fact]
    public void AReadOnlyWalFileCanBeQueriedAndRefusesACommit()
    {
        using var writable = Model();
        using (var seed = writable.OpenObjectSpace(_db.ConnectionString))
        {
            NewPerson(seed, "stored");
            seed.CommitChanges();
        }
        var schema = _db.SchemaFingerprint();
        var readOnly = new SqliteConnectionStringBuilder(_db.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
        using var checkOnly = new SpoModelBuilder().AddModule<TransactionModule>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly).Build(new SqliteProvider());

        using (var space = checkOnly.OpenObjectSpace(readOnly.ToString()))
        {
            var person = Assert.Single(space.Query<Person>().ToList());
            Assert.Equal("stored", person.Name);
            person.Name = "unsaved";

            var error = Assert.Throws<SqliteException>(space.CommitChanges);
            Assert.Equal(8, error.SqliteErrorCode); // SQLITE_READONLY
            Assert.True(space.IsModifiedObject(person));
        }

        Assert.Equal(schema, _db.SchemaFingerprint());
        using var verify = writable.OpenObjectSpace(_db.ConnectionString);
        var persisted = Assert.Single(verify.Query<Person>().ToList());
        Assert.Equal("stored", persisted.Name);
        Assert.Equal(1L, persisted.Version);
    }

    [Fact]
    public void ACommitThatWaitsForAnotherCopyOfTheAppGetsATypedErrorAndWorksAfterTheLockIsReleased()
    {
        var model = Model();
        model.OpenObjectSpace(_db.ConnectionString).Dispose(); // creates the tables
        using var space = model.OpenObjectSpace(_db.ConnectionString);
        NewPerson(space, "ann");

        using (var other = new SqliteConnection(_db.ConnectionString))
        {
            other.Open();
            using var held = other.BeginTransaction(); // the other copy holds the write lock

            var ex = Assert.Throws<SpoLockTimeoutException>(space.CommitChanges);
            Assert.Equal("SPO1113", ex.Code);
            Assert.DoesNotContain("database is locked", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, Rows());
        }

        space.CommitChanges(); // nothing was lost, the lock is gone
        Assert.Equal(1, Rows());
    }

    [Fact]
    public void ReadsKeepWorkingWhileAnotherConnectionHoldsTheWriteLock()
    {
        var model = Model();
        using (var seed = model.OpenObjectSpace(_db.ConnectionString))
        {
            NewPerson(seed, "ann");
            seed.CommitChanges();
        }

        using var other = new SqliteConnection(_db.ConnectionString);
        other.Open();
        using var held = other.BeginTransaction();
        using (var command = other.CreateCommand())
        {
            command.Transaction = held;
            command.CommandText = "DELETE FROM \"Person\"";
            command.ExecuteNonQuery(); // an uncommitted write in the file

            using var reader = model.OpenObjectSpace(_db.ConnectionString);
            Assert.Equal(1, reader.Query<Person>().Count()); // WAL: the reader sees the last committed state, and is not blocked
        }
    }

    [Fact]
    public async Task AWriteLockInAnotherProcessLeavesReadsAndRetryUsable()
    {
        using var model = Model();
        using (var seed = model.OpenObjectSpace(_db.ConnectionString))
        {
            NewPerson(seed, "stored");
            seed.CommitChanges();
        }

        var path = new SqliteConnectionStringBuilder(_db.ConnectionString).DataSource;
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(typeof(SqliteFileSafetyTests).Assembly.Location);
        start.ArgumentList.Add(AllocationProbeProgram.HoldFileWrite);
        start.ArgumentList.Add(path);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start the SQLite write probe.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            Assert.Equal(AllocationProbeProgram.WriteHeld, await child.StandardOutput.ReadLineAsync(deadline.Token));
            using var space = model.OpenObjectSpace(_db.ConnectionString);
            Assert.Equal("stored", Assert.Single(space.Query<Person>().ToList()).Name);
            NewPerson(space, "pending");

            var error = Assert.Throws<SpoLockTimeoutException>(space.CommitChanges);
            Assert.Equal("SPO1113", error.Code);
            Assert.Equal(1, space.Query<Person>().Count());
            Assert.True(space.IsNewObject(Assert.Single(space.ModifiedObjects)));

            await child.StandardInput.WriteLineAsync(AllocationProbeProgram.ReleaseWrite.AsMemory(), deadline.Token);
            await child.StandardInput.FlushAsync(deadline.Token);
            await child.WaitForExitAsync(deadline.Token);
            Assert.Equal(0, child.ExitCode);

            space.CommitChanges();
            Assert.False(space.IsModified);
            using var verify = model.OpenObjectSpace(_db.ConnectionString);
            Assert.Equal(["pending", "stored"], verify.Query<Person>().OrderBy(person => person.Name).Select(person => person.Name).ToList());
        }
        finally
        {
            if (!child.HasExited)
            {
                try
                {
                    child.Kill();
                }
                catch (InvalidOperationException) when (child.HasExited)
                {
                }
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await child.WaitForExitAsync(cleanup.Token);
            }
        }
    }

    // On Linux a process loses every POSIX lock on a file as soon as it closes any handle of it, so the provider must not read the header of a
    // database that a connection has open: another process would take the database for unused and delete the WAL under that connection.
    [Fact]
    public void ASecondOpenKeepsTheLockTheFirstConnectionHolds()
    {
        if (!OperatingSystem.IsLinux())
            return; // /proc/locks, and the lock rule itself, are Linux's here
        var provider = new SqliteProvider();
        using var first = provider.Open(_db.ConnectionString);
        Pragma(first, "CREATE TABLE t(v INTEGER)");
        Pragma(first, "SELECT count(*) FROM t");
        var inode = FileLocks.Inode(new SqliteConnectionStringBuilder(_db.ConnectionString).DataSource);
        var held = FileLocks.Held(inode);
        Assert.NotEmpty(held); // a WAL connection holds a shared lock on the database file while it is open

        using (provider.Open(_db.ConnectionString))
        {
        }

        using (new SqliteProvider().Open(_db.ConnectionString))
        {
        }

        Assert.Equal(held, FileLocks.Held(inode));
    }

    // A rollback-journal database has no shared-memory file to say that it is open: WAL is set at the first open of a file only, and a tool or
    // the application may set the mode back.
    [Fact]
    public void ASecondOpenKeepsTheLockOfARollbackJournalTransaction()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var provider = new SqliteProvider();
        using var first = provider.Open(_db.ConnectionString);
        Assert.Equal("delete", Pragma(first, "PRAGMA journal_mode = DELETE"));
        Pragma(first, "CREATE TABLE t(v INTEGER)");
        using var transaction = first.BeginTransaction(deferred: true);
        using var read = first.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT count(*) FROM t";
        read.ExecuteScalar();
        var path = new SqliteConnectionStringBuilder(_db.ConnectionString).DataSource;
        Assert.False(File.Exists(path + "-shm"));
        var inode = FileLocks.Inode(path);
        var held = FileLocks.Held(inode);
        Assert.NotEmpty(held);

        using (provider.Open(_db.ConnectionString))
        {
        }

        Assert.Equal(held, FileLocks.Held(inode));
    }

    // Once the last connection has closed, the header is read again: a file replaced since then is refused before SQLite sees it.
    [Fact]
    public void AFileReplacedAfterTheLastCloseIsRefusedAndNotChanged()
    {
        var provider = new SqliteProvider();
        var path = new SqliteConnectionStringBuilder(_db.ConnectionString).DataSource;
        var first = provider.Open(_db.ConnectionString);
        using (provider.Open(_db.ConnectionString))
        {
        }

        first.Close();
        first.Open();
        first.Dispose();
        SqliteConnection.ClearAllPools();
        var garbage = "short"u8.ToArray(); // shorter than a header: SQLite alone would take it for a new database
        File.WriteAllBytes(path, garbage);

        Assert.Throws<SpoDatabaseFileException>(() => provider.Open(_db.ConnectionString));
        Assert.Equal(garbage, File.ReadAllBytes(path));
    }

    // The warm driver pool makes the per-open allocation small enough to detect a 4 KB file buffer. Give this test its own
    // pool lifetime so the temporary file can be deleted when the fixture is disposed.
    [Fact]
    public void AnOpenOfAnOpenDatabaseAllocatesNoFileBuffer()
    {
        var provider = new SqliteProvider();
        var connectionString = new SqliteConnectionStringBuilder(_db.ConnectionString) { Pooling = true }.ToString();
        using var poolKey = new SqliteConnection(connectionString);
        try
        {
            using var first = provider.Open(connectionString);
            Pragma(first, "CREATE TABLE t(v INTEGER)");
            for (var i = 0; i < 50; i++)
                provider.Open(connectionString).Dispose();
            var best = long.MaxValue;
            for (var round = 0; round < 5; round++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < 100; i++)
                    provider.Open(connectionString).Dispose();
                best = Math.Min(best, (GC.GetAllocatedBytesForCurrentThread() - before) / 100);
            }

            // On 64-bit .NET 10 this measured 4,240 bytes before the two text functions and 5,552 with their cached delegates.
            // The three byte forms of the text functions, which read past a NUL, brought it to 8,104.
            // The driver still allocates its registration objects on direct opens. Keep the original 1,260-byte margin.
            const long budget = 8104 + (5500 - 4240);
            Assert.True(best < budget, $"one open allocated {best} bytes");
        }
        finally
        {
            SqliteConnection.ClearPool(poolKey);
        }
    }

    [Fact]
    public void AFileThatIsNotADatabaseFailsAtOpenAndIsNotChanged()
    {
        var path = new SqliteConnectionStringBuilder(_db.ConnectionString).DataSource;
        var garbage = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("this is not a database file. ", 40)));
        File.WriteAllBytes(path, garbage);

        var ex = Assert.Throws<SpoDatabaseFileException>(() => Model().OpenObjectSpace(_db.ConnectionString));
        Assert.Equal("SPO1194", ex.Code);
        Assert.Equal(SpoDatabaseFileProblem.NotADatabase, ex.Problem);
        Assert.DoesNotContain(path, ex.Message, StringComparison.Ordinal);

        SqliteConnection.ClearAllPools();
        Assert.Equal(garbage, File.ReadAllBytes(path)); // no table, no journal, nothing written
        Assert.False(File.Exists(path + "-wal"));
    }

    [Fact]
    public void ADatabaseWithADamagedHeaderFailsAtOpenWithATypedError()
    {
        var model = Model();
        using (var space = model.OpenObjectSpace(_db.ConnectionString))
        {
            NewPerson(space, "ann");
            space.CommitChanges();
        }

        model.ClearConnectionPools(); // a connection kept open on the file would serve it as it was
        SqliteConnection.ClearAllPools();
        var path = new SqliteConnectionStringBuilder(_db.ConnectionString).DataSource;
        foreach (var suffix in new[] { "-wal", "-shm" })
            File.Delete(path + suffix);
        var bytes = File.ReadAllBytes(path);
        for (var i = 0; i < 100; i++)
            bytes[i] = (byte)(0xA5 ^ i); // the 100-byte header is garbage
        File.WriteAllBytes(path, bytes);

        var ex = Assert.Throws<SpoDatabaseFileException>(() => Model().OpenObjectSpace(_db.ConnectionString));
        Assert.Equal("SPO1194", ex.Code);
    }

    [Fact]
    public void AnEmptyFileIsANewDatabase()
    {
        var path = new SqliteConnectionStringBuilder(_db.ConnectionString).DataSource;
        File.WriteAllBytes(path, []);

        using var space = Model().OpenObjectSpace(_db.ConnectionString);
        NewPerson(space, "ann");
        space.CommitChanges();
        Assert.Equal(1, Rows());
    }
}
