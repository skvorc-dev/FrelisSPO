using Microsoft.Data.Sqlite;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SQLite.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// D-88, card P1.F10.4a: the renderer refuses every statement on a tenant table that does not carry the row scope (SPO1153).
public sealed class RowScopeRendererTests
{
    private static readonly Guid Own = new("0199a000-0000-7000-8000-000000000001");
    private static readonly Guid Other = new("0199a000-0000-7000-8000-000000000002");

    private static readonly SchemaTable Orders = new("Orders",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Int32, false), new("Name", SpoStorageType.String, false)],
        ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    private static readonly SchemaTable Lines = new("Lines",
        [new("TenantId", SpoStorageType.Guid, false), new("Id", SpoStorageType.Int32, false), new("OrderId", SpoStorageType.Int32, false)],
        ["TenantId", "Id"]) { TenantColumn = "TenantId" };

    private static readonly SchemaTable Plain = new("Plain", [new("Id", SpoStorageType.Int32, false)], ["Id"]);

    // Guids as text, as the SQLite provider stores them.
    private static readonly SqlRenderer Renderer = new(SqliteDialect.Instance, (_, value, _) => value is Guid g ? g.ToString() : value ?? DBNull.Value);

    private static SpoPredicate Scoped(SpoPredicate? where = null, Guid? tenant = null) =>
        where is null ? new SpoScopePredicate("TenantId", tenant ?? Own) : new SpoAndPredicate(new SpoScopePredicate("TenantId", tenant ?? Own), where);

    private static void Refused(Action render) =>
        Assert.Equal(SpoObjectSpaceException.UnscopedStatement, Assert.Throws<SpoObjectSpaceException>(render).Code);

    [Fact]
    public void TheScopeComesFirstAndTheUserFilterStaysInItsOwnParentheses()
    {
        var where = new SpoOrPredicate(new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, "a"), new SpoConstantPredicate(true));
        var statement = Renderer.Select(new SpoQuery(Orders, Scoped(where), [], null, null));

        Assert.Contains("WHERE \"TenantId\" = $p0 AND ((", statement.Text, StringComparison.Ordinal);
        Assert.Equal(Own.ToString(), statement.Parameters[0]);
    }

    [Fact]
    public void AnOrOrATautologyInTheUserFilterNeverReadsAnotherTenantsRows()
    {
        using var connection = Seed();
        var tautology = new SpoOrPredicate(new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, "x' OR '1'='1"), new SpoConstantPredicate(true));
        var either = new SpoOrPredicate(new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, 1), new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, 2));

        Assert.Equal(["own-1", "own-2"], Names(connection, Renderer.Select(new SpoQuery(Orders, Scoped(tautology), [new SpoOrdering("Id", false)], null, null))));
        Assert.Equal(["own-1", "own-2"], Names(connection, Renderer.Select(new SpoQuery(Orders, Scoped(either), [new SpoOrdering("Id", false)], null, null))));
        Assert.Equal(["other-1"], Names(connection, Renderer.Select(new SpoQuery(Orders, Scoped(either, Other), [], null, null))));
    }

    [Fact]
    public void AQueryCountAggregateOrExistsOnATenantTableWithoutTheScopeIsRefused()
    {
        var unscoped = new SpoQuery(Orders, new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, 1), [], null, null);
        var empty = new SpoQuery(Orders, null, [], null, null);

        Refused(() => Renderer.Select(unscoped));
        Refused(() => Renderer.Select(empty));
        Refused(() => Renderer.Count(unscoped));
        Refused(() => Renderer.Exists(unscoped));
        Refused(() => Renderer.Aggregate(unscoped, SpoAggregate.Max, "Id", out _));
        Refused(() => Renderer.SelectBatches(unscoped));
    }

    [Fact]
    public void AScopeThatIsNotTheFirstConjunctOrNamesAnotherColumnIsRefused()
    {
        var late = new SpoAndPredicate(new SpoConstantPredicate(true), new SpoScopePredicate("TenantId", Own));
        var underOr = new SpoOrPredicate(new SpoScopePredicate("TenantId", Own), new SpoConstantPredicate(true));
        var wrong = new SpoScopePredicate("Name", Own);

        Refused(() => Renderer.Select(new SpoQuery(Orders, late, [], null, null)));
        Refused(() => Renderer.Select(new SpoQuery(Orders, underOr, [], null, null)));
        Refused(() => Renderer.Select(new SpoQuery(Orders, wrong, [], null, null)));
    }

    [Fact]
    public void AJoinedTenantTableWithoutItsOwnScopeIsRefused()
    {
        var inner = new SpoQuery(Lines, null, [], null, null) { Alias = "l" };
        var joined = new SpoQuery(Orders, Scoped(), [], null, null) { Alias = "o", Join = new SpoJoin(inner, "Id", "OrderId") };

        Refused(() => Renderer.Select(joined));
        var statement = Renderer.Select(joined with { Join = new SpoJoin(inner with { Where = Scoped() }, "Id", "OrderId") });
        Assert.Contains("WHERE \"o\".\"TenantId\" = $p0 AND \"l\".\"TenantId\" = $p1", statement.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AProbeOnATenantTableWithoutTheScopeIsRefused()
    {
        var match = new SpoComparisonPredicate("OrderId", SpoComparisonOperator.Equal, 1);

        Refused(() => Renderer.Probe([(Plain, new SpoConstantPredicate(true)), (Lines, match)]));
        Assert.Contains("\"TenantId\" = $p", Renderer.Probe([(Lines, Scoped(match))]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AKeyedStatementOrInsertWithoutTheTenantColumnIsRefused()
    {
        var view = RowScope.View(Orders);
        var id = (Orders.Columns[1], (object)1);
        var name = (Orders.Columns[2], (object)"n");

        Assert.Equal("TenantId", view.TenantColumn);
        Assert.DoesNotContain(view.Columns, c => c.Name == "TenantId");
        Refused(() => Renderer.ReadRow(Orders, [id]));
        Refused(() => Renderer.ReadRow(view, [id]));
        Refused(() => Renderer.Update(Orders, [name], [id], null));
        Refused(() => Renderer.Delete(Orders, [id], null));
        Refused(() => Renderer.Insert(view, [1, "n"]));
        Assert.Contains("\"TenantId\" = $p0 AND \"Id\" = $p1", Renderer.Delete(Orders, [(Orders.Columns[0], Own), id], null).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ATableWithoutTenantModeRendersAsBefore()
    {
        var statement = Renderer.Select(new SpoQuery(Plain, new SpoComparisonPredicate("Id", SpoComparisonOperator.Equal, 1), [], null, null));

        Assert.Equal("SELECT \"Id\" FROM \"Plain\" WHERE (\"Id\" IS $p0)", statement.Text);
        Assert.Throws<ArgumentException>(() => Renderer.Select(new SpoQuery(Plain, new SpoScopePredicate("Id", Own), [], null, null)));
    }

    [Fact]
    public void TheViewRowAndStampMapBetweenTheViewAndTheStoredTable()
    {
        var view = RowScope.View(Orders);

        Assert.Same(Orders, view.StoredTable);
        Assert.Equal(["Id"], view.PrimaryKey);
        Assert.Equal([1, "n"], RowScope.Row(view, [Own, 1, "n"])!);
        Assert.Same(Plain, RowScope.View(Plain));
    }

    private static SqliteConnection Seed()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var create = connection.CreateCommand();
        create.CommandText = "CREATE TABLE \"Orders\" (\"TenantId\" TEXT NOT NULL, \"Id\" INTEGER NOT NULL, \"Name\" TEXT NOT NULL, PRIMARY KEY (\"TenantId\", \"Id\"));"
            + $"INSERT INTO \"Orders\" VALUES ('{Own}', 1, 'own-1'), ('{Own}', 2, 'own-2'), ('{Other}', 1, 'other-1'), ('{Other}', 3, 'other-3');";
        create.ExecuteNonQuery();
        return connection;
    }

    private static List<string> Names(SqliteConnection connection, SqlStatement statement)
    {
        using var command = connection.CreateCommand();
        command.CommandText = statement.Text;
        for (var i = 0; i < statement.Parameters.Count; i++)
            command.Parameters.AddWithValue("$p" + i, statement.Parameters[i]);
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
            names.Add(reader.GetString(2));
        return names;
    }
}
