using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Sql;

// Card P1.F18.2: the joins of reference paths, as the renderer draws them from SpoQuery.References.
public sealed partial class SqlRendererTests
{
    private static readonly SchemaTable Orders = new("Orders",
        [new("Id", SpoStorageType.Int32, false), new("Customer", SpoStorageType.Int32, true), new("Total", SpoStorageType.Int32, false)], ["Id"]);

    private static readonly SchemaTable Customers = new("Customers",
        [new("Id", SpoStorageType.Int32, false), new("Name", SpoStorageType.String, false), new("Country", SpoStorageType.Int32, true)], ["Id"]);

    private static readonly SchemaTable Countries = new("Countries",
        [new("Id", SpoStorageType.Int32, false), new("Name", SpoStorageType.String, false)], ["Id"]);

    private static readonly SpoReferenceJoin[] TwoLevels =
    [
        new("Customer", null, "Customer", Customers, "Id", null, true),
        new("Customer.Country", "Customer", "Country", Countries, "Id", null, true),
    ];

    [Fact]
    public void EveryReferencePathIsOneLeftJoinAndItsColumnsAreQualifiedWithItsAlias()
    {
        var query = new SpoQuery(Orders,
            new SpoAndPredicate(
                new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "ann"),
                new SpoComparisonPredicate("Customer.Country.Name", SpoComparisonOperator.NotEqual, "x")),
            [new SpoOrdering("Customer.Country.Name", false), new SpoOrdering("Customer.Name", true)], null, null)
        { Alias = "t", References = TwoLevels };

        var sql = Renderer.Select(query).Text;

        Assert.Contains(""" FROM "Orders" AS "t" LEFT JOIN "Customers" AS "t_r1" ON "t"."Customer" = "t_r1"."Id" LEFT JOIN "Countries" AS "t_r2" ON "t_r1"."Country" = "t_r2"."Id" WHERE """, sql, StringComparison.Ordinal);
        Assert.Contains("\"t_r1\".\"Name\" IS NOT DISTINCT FROM $1", sql, StringComparison.Ordinal);
        // A path column is nullable: != keeps the rows without a target (the null rule, card P1.F18.1).
        Assert.Contains("\"t_r2\".\"Name\" IS DISTINCT FROM $2", sql, StringComparison.Ordinal);
        Assert.EndsWith(""" ORDER BY "t_r2"."Name" ASC NULLS FIRST, "t_r1"."Name" DESC NULLS LAST""", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void APathUsedTwiceIsJoinedOnce()
    {
        var query = new SpoQuery(Orders,
            new SpoOrPredicate(
                new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "ann"),
                new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "bob")),
            [new SpoOrdering("Customer.Name", false)], null, null, ["Id", "Customer.Name"])
        { Alias = "t", References = TwoLevels[..1] };

        var sql = Renderer.Select(query).Text;

        Assert.StartsWith("""SELECT "t"."Id", "t_r1"."Name" FROM""", sql, StringComparison.Ordinal);
        Assert.Single(sql.Split(" LEFT JOIN ")[1..]);
        Assert.True(SqlRenderer.SelectedColumns(query)[1].IsNullable);
    }

    [Fact]
    public void CountsAndExistsKeepTheJoinsInsideTheirRows()
    {
        var query = new SpoQuery(Orders, new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "ann"), [], null, null)
        { Alias = "t", References = TwoLevels[..1] };

        Assert.Contains("""LEFT JOIN "Customers" AS "t_r1" ON "t"."Customer" = "t_r1"."Id" WHERE""", Renderer.Count(query).Text, StringComparison.Ordinal);
        Assert.Contains("""LEFT JOIN "Customers" AS "t_r1" ON "t"."Customer" = "t_r1"."Id" WHERE""", Renderer.Exists(query).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheJoinedSidesOwnConditionsGoIntoItsOn()
    {
        var query = new SpoQuery(Orders, new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "ann"), [], null, null)
        {
            Alias = "t",
            References = [new("Customer", null, "Customer", Customers, "Id", new SpoNullCheckPredicate("Country", true), true)],
        };

        var sql = Renderer.Select(query).Text;

        var on = sql[sql.IndexOf(" ON ", StringComparison.Ordinal)..sql.IndexOf(" WHERE ", StringComparison.Ordinal)];
        Assert.StartsWith(""" ON "t"."Customer" = "t_r1"."Id" AND """, on, StringComparison.Ordinal);
        Assert.Contains("\"t_r1\".\"Country\" IS NULL", on, StringComparison.Ordinal);
    }

    private sealed record BoundValue(SchemaColumn Column, object Value, string Table);

    [Fact]
    public void ATemplateBindsARowComparisonAsTheFirstRenderingDoes()
    {
        var small = new SchemaColumn("Small", SpoStorageType.Int32, false) { ExistingStorage = new(ExistingColumnKind.Int16) };
        var table = new SchemaTable("T", [new("Id", SpoStorageType.Int32, false), small], ["Id"]);
        var renderer = new SqlRenderer(new NumberedDialect(rows: true),
            (column, value, name) => column.ExistingStorage is { } storage ? ExistingColumnValues.Write(value!, column, storage, name) : value!);
        var renders = new List<bool>();
        var render = new SpoRenderSlot(false, renders.Add);
        SpoQuery Query(int value) => new(table, new SpoRowComparisonPredicate(["Small", "Id"], SpoComparisonOperator.GreaterThan, [value, 1]), [], null, null)
        { Render = render };

        _ = renderer.Select(Query(5));
        var beyond = Query(40000); // past a smallint: the comparison goes with the wider type, not as a refused write
        var selected = renderer.Select(beyond);

        Assert.True(SelectTemplate.Same(renderer.Select(beyond with { Render = null }), selected));
        Assert.Equal([false, true], renders);
    }


    [Fact]
    public void ATemplateBindsTheExactPathColumnAndTheCurrentScopeAfterPaging()
    {
        var renderer = new SqlRenderer(new NumberedDialect(), (column, value, table) => new BoundValue(column, value!, table));
        var renders = new List<bool>();
        var render = new SpoRenderSlot(false, renders.Add);

        SpoQuery Query(string customer, string region, int take) => new(Orders,
            new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, customer),
            [new SpoOrdering("Customer.Country.Name", false)], 1, take)
        {
            Alias = "t",
            References =
            [
                TwoLevels[0] with { On = new SpoComparisonPredicate("Name", SpoComparisonOperator.NotEqual, customer + "-other") },
                TwoLevels[1] with { On = new SpoComparisonPredicate("Name", SpoComparisonOperator.Equal, region) },
            ],
            Render = render,
        };

        _ = renderer.Select(Query("ann", "west", 3));
        _ = renderer.Count(Query("ann", "west", 3));
        var warmed = Query("bob", "north", 5);
        var selected = renderer.Select(warmed);
        var counted = renderer.Count(warmed);
        Assert.True(SelectTemplate.Same(renderer.Select(warmed with { Render = null }), selected));
        Assert.True(SelectTemplate.Same(renderer.Count(warmed with { Render = null }), counted));
        Assert.Equal([false, false, true, true], renders);
        Assert.Equal(new BoundValue(Customers.Columns[1] with { IsNullable = true }, "bob", Orders.Name),
            Assert.IsType<BoundValue>(selected.Parameters[0]));
        Assert.Equal(new BoundValue(Countries.Columns[1], "north", Countries.Name),
            Assert.IsType<BoundValue>(selected.Parameters[^1]));

        var unscoped = warmed with { References = [warmed.References![0] with { Scoped = false }, warmed.References[1]] };
        Assert.Equal(SpoObjectSpaceException.UnscopedStatement, Assert.Throws<SpoObjectSpaceException>(() => renderer.Select(unscoped)).Code);
    }

    [Fact]
    public void AJoinThatDidNotPassTheRowScopeIsRefusedEvenOnAPlainTable()
    {
        // A model with a read filter on the target has no tenant column to notice: the renderer refuses every join the row scope did not build.
        var query = new SpoQuery(Orders, new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "ann"), [], null, null)
        { Alias = "t", References = [new("Customer", null, "Customer", Customers, "Id")] };

        Assert.Equal(SpoObjectSpaceException.UnscopedStatement, Assert.Throws<SpoObjectSpaceException>(() => Renderer.Select(query)).Code);
    }

    [Fact]
    public void ATenantTableIsNeverJoinedWithoutItsRowScope()
    {
        var tenantCustomers = new SchemaTable("Customers", [new("Id", SpoStorageType.Int32, false), new("TenantId", SpoStorageType.Guid, false), new("Name", SpoStorageType.String, false)], ["Id"]) { TenantColumn = "TenantId" };
        var query = new SpoQuery(Orders, new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "ann"), [], null, null)
        { Alias = "t", References = [new("Customer", null, "Customer", tenantCustomers, "Id")] };

        var error = Assert.Throws<SpoObjectSpaceException>(() => Renderer.Select(query));

        Assert.Equal(SpoObjectSpaceException.UnscopedStatement, error.Code);
    }

    [Theory]
    [InlineData("Customer.Name\" OR 1=1 --")]
    [InlineData("Customer.Missing")]
    [InlineData("Nowhere.Name")]
    [InlineData("Customer.Country.Name; DROP TABLE Orders")]
    public void APathColumnThatTheJoinedTableLacksIsRefused(string column)
    {
        var query = new SpoQuery(Orders, new SpoComparisonPredicate(column, SpoComparisonOperator.Equal, "ann"), [], null, null)
        { Alias = "t", References = TwoLevels };

        Assert.Throws<ArgumentException>(() => Renderer.Select(query));
    }

    [Fact]
    public void ReferencePathsNeedAnAliasAndTheirParentsFirst()
    {
        var where = new SpoComparisonPredicate("Customer.Name", SpoComparisonOperator.Equal, "ann");

        Assert.Throws<ArgumentException>(() => Renderer.Select(new SpoQuery(Orders, where, [], null, null) { References = TwoLevels }));
        Assert.Throws<ArgumentException>(() => Renderer.Select(new SpoQuery(Orders, where, [], null, null) { Alias = "t", References = [TwoLevels[1], TwoLevels[0]] }));
        Assert.Throws<ArgumentException>(() => Renderer.Select(new SpoQuery(Orders, where, [], null, null) { Alias = "t", References = [TwoLevels[0], TwoLevels[0]] }));
    }
}
