using Frelis.SPO.Benchmarks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Frelis.SPO.Tests.Benchmarks;

/// <summary>The EF Core side of the benchmarks maps the table FrankenSPO creates, so both do the same work.</summary>
public sealed class EfCoreMappingTests
{
    [Fact]
    public void TheBenchmarkContextMapsExactlyTheColumnsOfTheTable()
    {
        using var table = new Table();
        using var context = new BenchmarkDbContext(table.Options);
        var entity = context.Model.FindEntityType(typeof(BenchmarkItem))!;

        // SQLite names are not case-sensitive.
        var mapped = entity.GetProperties().Select(p => p.GetColumnName()).Order(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(table.Columns().Order(StringComparer.OrdinalIgnoreCase), mapped, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Table : BenchmarkBase, IDisposable
    {
        public Table() => InitializeEnvironment();

        public DbContextOptions<BenchmarkDbContext> Options => EfOptions;

        public List<string> Columns()
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM pragma_table_info('benchmark_items')";
            using var reader = command.ExecuteReader();
            var columns = new List<string>();
            while (reader.Read())
                columns.Add(reader.GetString(0));
            return columns;
        }

        public void Dispose() => CleanupEnvironment();
    }
}
