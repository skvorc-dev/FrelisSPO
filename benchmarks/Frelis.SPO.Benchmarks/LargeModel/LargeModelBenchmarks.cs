using BenchmarkDotNet.Attributes;
using Microsoft.Data.Sqlite;
using Npgsql;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.SQLite;

namespace Frelis.SPO.Benchmarks.LargeModel;

/// <summary>Marks the benchmarks that need a PostgreSQL server; they run only when <c>FRANKENSPO_PG</c> is set (PERF-01).</summary>
public interface IRequiresPostgreSql;

internal static class LargeModelSetup
{
    // The model of the requested size: 300 or 600 entities (Large300Module / Large600Module).
    public static SpoModelBuilder Builder(int entities) => entities switch
    {
        300 => new SpoModelBuilder().AddModule<Large300Module>(),
        600 => new SpoModelBuilder().AddModule<Large600Module>(),
        _ => throw new ArgumentOutOfRangeException(nameof(entities)),
    };

    public static void DeleteSqliteFiles(IEnumerable<string> paths)
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in paths)
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                if (File.Exists(file))
                    File.Delete(file);
    }

    public static string NewSqlitePath() => Path.Combine(Path.GetTempPath(), $"frankenspo_large_{Guid.NewGuid():N}.db");

    public static string PostgreSqlConnectionString() =>
        Environment.GetEnvironmentVariable("FRANKENSPO_PG") is { Length: > 0 } cs
            ? cs
            : throw new InvalidOperationException("FRANKENSPO_PG is not set; the PostgreSQL benchmarks are filtered out without it.");

    public static string NewSchema(string connectionString)
    {
        var schema = "bench_large_" + Guid.NewGuid().ToString("N");
        using var admin = new NpgsqlConnection(connectionString);
        admin.Open();
        using var create = admin.CreateCommand();
        create.CommandText = $"CREATE SCHEMA \"{schema}\"";
        create.ExecuteNonQuery();
        return schema;
    }

    public static string ConnectionStringFor(string connectionString, string schema) =>
        new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema }.ConnectionString;

    public static NpgsqlDataSource DataSourceFor(string connectionString, string schema) =>
        new NpgsqlDataSourceBuilder(ConnectionStringFor(connectionString, schema)).Build();

    public static void DropSchemas(string connectionString, IEnumerable<string> schemas)
    {
        using var admin = new NpgsqlConnection(connectionString);
        admin.Open();
        foreach (var schema in schemas)
        {
            using var drop = admin.CreateCommand();
            drop.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
            drop.ExecuteNonQuery();
        }
    }
}

/// <summary>Builds the model from its generated metadata: no database is touched (PERF-01).</summary>
[ShortRunJob]
public class LargeModelBuildBenchmarks
{
    [Params(300, 600)] public int Entities;

    [Benchmark]
    public SpoModel BuildSqliteModel() => LargeModelSetup.Builder(Entities).Build(new SqliteProvider());
}

/// <summary>The first <c>OpenObjectSpace</c> on an empty SQLite file: it creates every table, index and foreign key (PERF-01).</summary>
[ShortRunJob]
[InvocationCount(1)]
public class SqliteFirstOpenBenchmarks
{
    [Params(300, 600)] public int Entities;

    private SpoModel _model = null!;
    private string _path = "";
    private readonly List<string> _paths = [];

    [GlobalSetup]
    public void Setup() => _model = LargeModelSetup.Builder(Entities).Build(new SqliteProvider());

    [IterationSetup]
    public void NewEmptyFile()
    {
        _path = LargeModelSetup.NewSqlitePath();
        _paths.Add(_path);
    }

    [Benchmark]
    public void FirstOpenCreateOrCheck()
    {
        using var space = _model.OpenObjectSpace($"Data Source={_path}");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _model.Dispose();
        LargeModelSetup.DeleteSqliteFiles(_paths);
    }
}

/// <summary>Opens an existing SQLite file that matches the model in <c>CheckOnly</c> mode (PERF-01).</summary>
[ShortRunJob]
[InvocationCount(1)]
public class SqliteCheckOnlyBenchmarks
{
    [Params(300, 600)] public int Entities;

    private SpoModel _create = null!;
    private SpoModel _check = null!;
    private string _path = "";
    private readonly List<string> _paths = [];

    [GlobalSetup]
    public void Setup()
    {
        _create = LargeModelSetup.Builder(Entities).Build(new SqliteProvider());
        _check = LargeModelSetup.Builder(Entities).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(new SqliteProvider());
    }

    // The file already holds the schema, written by CreateOrCheck; that work is set up here, not measured.
    [IterationSetup]
    public void ExistingFile()
    {
        _path = LargeModelSetup.NewSqlitePath();
        _paths.Add(_path);
        using var space = _create.OpenObjectSpace($"Data Source={_path}");
    }

    [Benchmark]
    public void CheckOnlyOpen()
    {
        using var space = _check.OpenObjectSpace($"Data Source={_path}");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _check.Dispose();
        _create.Dispose();
        LargeModelSetup.DeleteSqliteFiles(_paths);
    }
}

/// <summary>The first <c>OpenObjectSpace</c> on an empty PostgreSQL schema, <c>CreateOrCheck</c> (PERF-01). Needs <c>FRANKENSPO_PG</c>.</summary>
[ShortRunJob]
[InvocationCount(1)]
public class PostgreSqlFirstOpenBenchmarks : IRequiresPostgreSql
{
    [Params(300, 600)] public int Entities;

    private string _connectionString = "";
    private readonly List<string> _schemas = [];
    private readonly List<NpgsqlDataSource> _sources = [];
    private SpoModel _model = null!;

    [GlobalSetup]
    public void Setup() => _connectionString = LargeModelSetup.PostgreSqlConnectionString();

    [IterationSetup]
    public void NewEmptySchema()
    {
        var schema = LargeModelSetup.NewSchema(_connectionString);
        _schemas.Add(schema);
        var source = LargeModelSetup.DataSourceFor(_connectionString, schema);
        _sources.Add(source);
        _model = LargeModelSetup.Builder(Entities).Build(new PostgreSqlProvider(source));
    }

    [Benchmark]
    public void FirstOpenCreateOrCheck()
    {
        using var space = _model.OpenObjectSpace();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var source in _sources)
            source.Dispose();
        LargeModelSetup.DropSchemas(_connectionString, _schemas);
    }
}

/// <summary>Opens an existing PostgreSQL schema that matches the model in <c>CheckOnly</c> mode (PERF-01). Needs <c>FRANKENSPO_PG</c>.</summary>
[ShortRunJob]
[InvocationCount(1)]
public class PostgreSqlCheckOnlyBenchmarks : IRequiresPostgreSql
{
    [Params(300, 600)] public int Entities;

    private string _connectionString = "";
    private readonly List<string> _schemas = [];
    private readonly List<NpgsqlDataSource> _sources = [];
    private NpgsqlDataSource _source = null!;
    private SpoModel _create = null!;
    private SpoModel _check = null!;

    [GlobalSetup]
    public void Setup() => _connectionString = LargeModelSetup.PostgreSqlConnectionString();

    // The schema already holds the tables, written by CreateOrCheck; that work is set up here, not measured.
    [IterationSetup]
    public void ExistingSchema()
    {
        var schema = LargeModelSetup.NewSchema(_connectionString);
        _schemas.Add(schema);
        _source = LargeModelSetup.DataSourceFor(_connectionString, schema);
        _sources.Add(_source);
        _create = LargeModelSetup.Builder(Entities).Build(new PostgreSqlProvider(_source));
        _check = LargeModelSetup.Builder(Entities).UseSchemaMode(SpoSchemaMode.CheckOnly).Build(new PostgreSqlProvider(_source));
        using var space = _create.OpenObjectSpace();
    }

    [Benchmark]
    public void CheckOnlyOpen()
    {
        using var space = _check.OpenObjectSpace();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var source in _sources)
            source.Dispose();
        LargeModelSetup.DropSchemas(_connectionString, _schemas);
    }
}
