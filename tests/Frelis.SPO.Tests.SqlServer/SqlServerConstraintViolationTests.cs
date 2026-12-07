using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// Constraint errors of a real SQL Server as the typed violations (card P1.F12.7): error numbers 2627, 2601, 515 and 547.
/// </summary>
/// <remarks>
/// The shared <c>ConstraintViolationTests</c> put a unique index on a text column the model does not know as a key. Such a column is
/// <c>nvarchar(max)</c> here, which no index can cover, so these tests take the same entities, let the provider create the tables and
/// add the constraints the model does not know afterwards, on columns SQL Server can index. A foreign key is always checked at once:
/// SQL Server has no deferred constraints.
/// </remarks>
public sealed class SqlServerConstraintViolationTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private const string HostilePayload = "evil'; DROP TABLE \"ConstraintItem\"; --";

    private SpoModel? _model;

    // One model for the test: the tables are created at the first open, and the extra constraints are added behind it.
    private ISpoObjectSpace Open() =>
        (_model ??= new SpoModelBuilder().AddModule<ConstraintViolationModule>().Build(NewProvider())).OpenObjectSpace(Db);

    private void CreateTables(params string[] constraints)
    {
        using (Open())
        {
        }
        foreach (var constraint in constraints)
            Db.Execute(constraint);
    }

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""), System.Globalization.CultureInfo.InvariantCulture);

    private static ConstraintItem NewItem(ISpoObjectSpace space, string sku, decimal price, string name = "Item")
    {
        var item = space.CreateObject<ConstraintItem>();
        item.Sku = sku;
        item.RequiredName = name;
        item.Price = price;
        return item;
    }

    private static void AssertNoPayloadLeak(SpoConstraintViolationException ex)
    {
        Assert.DoesNotContain(HostilePayload, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP TABLE", ex.Message, StringComparison.OrdinalIgnoreCase);
        if (ex.Constraint is not null)
            Assert.DoesNotContain(HostilePayload, ex.Constraint, StringComparison.OrdinalIgnoreCase);
        foreach (var column in ex.Columns)
            Assert.DoesNotContain(HostilePayload, column, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void ADuplicatePrimaryKeyIsAUniqueViolationThatNamesTheKey()
    {
        CreateTables();
        var id = Guid.CreateVersion7();
        using (var seed = Open())
        {
            seed.CreateObject<ConstraintParent>(id).Name = "first";
            seed.CommitChanges();
        }

        using var clash = Open();
        clash.CreateObject<ConstraintParent>(id).Name = HostilePayload;
        var ex = Assert.Throws<SpoUniqueViolationException>(() => clash.CommitChanges());

        Assert.Equal("SPO1028", ex.Code);
        Assert.Equal("ConstraintParent", ex.Table);
        Assert.Equal(typeof(ConstraintParent).FullName, ex.Entity);
        Assert.Equal(["Id"], ex.Columns);
        Assert.NotNull(ex.InnerException);
        AssertNoPayloadLeak(ex);
        Assert.Equal(1L, Count("ConstraintParent"));
    }

    [ConformanceFact]
    public void ADuplicateInAUniqueIndexIsAUniqueViolationOnInsertAndOnUpdate()
    {
        CreateTables("CREATE UNIQUE INDEX \"ux_constraint_item_price\" ON \"ConstraintItem\" (\"Price\")");
        Guid second;
        using (var seed = Open())
        {
            NewItem(seed, "SKU-A", 10m);
            second = NewItem(seed, "SKU-B", 20m).Id;
            seed.CommitChanges();
        }

        using (var clash = Open())
        {
            NewItem(clash, "SKU-C", 10m, HostilePayload);
            var ex = Assert.Throws<SpoUniqueViolationException>(() => clash.CommitChanges());
            Assert.Equal("SPO1028", ex.Code);
            Assert.Equal("ConstraintItem", ex.Table);
            Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
            Assert.Equal("ux_constraint_item_price", ex.Constraint);
            Assert.NotNull(ex.InnerException);
            AssertNoPayloadLeak(ex);
        }

        using (var space = Open())
        {
            var item = space.GetObjectByKey<ConstraintItem>(second)!;
            item.Price = 10m;
            item.RequiredName = HostilePayload;
            var ex = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
            Assert.Equal("ux_constraint_item_price", ex.Constraint);
            AssertNoPayloadLeak(ex);

            // Nothing was written, and the ObjectSpace is usable: another price commits.
            item.Price = 30m;
            item.RequiredName = "Item B";
            space.CommitChanges();
        }

        Assert.Equal(2L, Count("ConstraintItem"));
    }

    [ConformanceFact]
    public void ANullInARequiredColumnIsANotNullViolationThatNamesTheColumn()
    {
        CreateTables();
        using var space = Open();
        var item = NewItem(space, "SKU-NULL", 10m);
        item.RequiredName = null!; // on purpose: the database refuses it, not the property

        var ex = Assert.Throws<SpoNotNullViolationException>(() => space.CommitChanges());

        Assert.Equal(SpoNotNullViolationException.ErrorCode, ex.Code);
        Assert.Equal("ConstraintItem", ex.Table);
        Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
        Assert.Equal(["RequiredName"], ex.Columns);
        Assert.NotNull(ex.InnerException);
        Assert.Equal(0L, Count("ConstraintItem"));
    }

    [ConformanceFact]
    public void AMissingParentIsAForeignKeyViolationAndTheChangeStaysPending()
    {
        CreateTables("ALTER TABLE \"ConstraintItem\" ADD CONSTRAINT \"fk_item_parent\" FOREIGN KEY (\"ParentId\") REFERENCES \"ConstraintParent\" (\"Id\")");
        using var space = Open();
        var item = NewItem(space, "SKU-FK", 15m, HostilePayload);
        item.ParentId = Guid.CreateVersion7();

        var ex = Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());

        Assert.Equal("SPO1029", ex.Code);
        Assert.Equal("ConstraintItem", ex.Table);
        Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
        Assert.Equal("fk_item_parent", ex.Constraint);
        Assert.NotNull(ex.InnerException);
        AssertNoPayloadLeak(ex);
        Assert.Equal(0L, Count("ConstraintItem"));

        // The ObjectSpace is not discarded: without the missing parent the same object commits.
        item.ParentId = null;
        space.CommitChanges();
        Assert.Equal(1L, Count("ConstraintItem"));
    }

    [ConformanceFact]
    public void AValueACheckConstraintRefusesIsACheckViolation()
    {
        CreateTables("ALTER TABLE \"ConstraintItem\" ADD CONSTRAINT \"ck_item_price\" CHECK (\"Price\" >= 0)");
        using var space = Open();
        NewItem(space, "SKU-CHECK", -5m, HostilePayload);

        var ex = Assert.Throws<SpoCheckViolationException>(() => space.CommitChanges());

        Assert.Equal(SpoCheckViolationException.ErrorCode, ex.Code);
        Assert.Equal("ConstraintItem", ex.Table);
        Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
        Assert.NotNull(ex.InnerException);
        AssertNoPayloadLeak(ex);
        Assert.Equal(0L, Count("ConstraintItem"));
    }

    [ConformanceFact]
    public void AnotherServerErrorIsNotWrappedAsAConstraintViolation()
    {
        CreateTables();
        using var space = Open();
        // A column dropped behind the ObjectSpace's back: the INSERT fails with an error that is no constraint.
        Db.Execute("ALTER TABLE \"ConstraintItem\" DROP COLUMN \"Price\"");
        NewItem(space, "SKU-X", 10m);

        var ex = Record.Exception(() => space.CommitChanges());

        Assert.NotNull(ex);
        Assert.False(ex is SpoConstraintViolationException, $"Expected the driver's error but got {ex.GetType().Name}");
    }
}
