using BenchmarkDotNet.Attributes;
using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Benchmarks;

/// <summary>
/// The base of the line-of-business scenarios (card P1.F6.1). Each scenario class runs in three modes (plain, company, secured) on SQLite and,
/// when <c>FRANKENSPO_PG</c> or <c>FRANKENSPO_MSSQL</c> names a server, on PostgreSQL or SQL Server. A scenario is a new ObjectSpace (a new context, a new connection) per call.
/// </summary>
/// <remarks>
/// Before the first measurement every method of a scenario runs once and its result is checked against what the data must give, so a scenario
/// that reads or writes the wrong thing stops the run instead of producing a number. On a server only the FrankenSPO method runs (the
/// report mode of D-144; the other libraries are measured there by the comparison suite, step F13).
/// </remarks>
[MemoryDiagnoser]
public abstract class LobBenchmarkBase : BenchmarkBase
{
    [Params(LobMode.Plain, LobMode.Company, LobMode.Secured)]
    public LobMode Mode { get; set; }

    [Params(LobProvider.Sqlite, LobProvider.PostgreSql, LobProvider.SqlServer)]
    public LobProvider Provider { get; set; }

    internal LobEnvironment Env { get; private set; } = null!;

    private protected LobDapper? DapperSide { get; private set; }

    private protected LobEf? EfSide { get; private set; }

    private protected HandWrittenBaseline? HandWrittenSide { get; private set; }

    [GlobalSetup]
    public void Setup()
    {
        Env = new LobEnvironment(Mode, Provider);
        if (Provider == LobProvider.Sqlite)
        {
            var connectionString = Env.SqliteConnectionString!;
            var sql = LobSql.For(Mode);
            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                // The same production-grade settings as the other scenarios, and the index every read by value uses.
                command.CommandText = $"PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000; CREATE INDEX IF NOT EXISTS ix_{sql.Items}_value ON {sql.Items} (Value);";
                command.ExecuteNonQuery();
            }
            DapperSide = new LobDapper(connectionString, Mode);
            EfSide = new LobEf(connectionString, Mode);
            HandWrittenSide = new HandWrittenBaseline(connectionString, Mode);
        }
        Verify();
    }

    [GlobalCleanup]
    public void Cleanup() => Env.Dispose();

    /// <summary>Runs every method of the scenario once and checks what it read or wrote.</summary>
    protected abstract void Verify();

    protected static void Expect<T>(T actual, T expected, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new InvalidOperationException($"The scenario check failed: {what} is {actual}, expected {expected}.");
    }
}
