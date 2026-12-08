using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("b1c2d3e4-f5a6-4b7c-8d9e-0f1a2b3c4d51")]
public partial class ConstraintItem : SPOBaseObject
{
    [SpoField(1)] public string Sku { get => field; set => SetPropertyValue(nameof(Sku), ref field, value); } = "";
    [SpoField(2)] public string RequiredName { get => field; set => SetPropertyValue(nameof(RequiredName), ref field, value); } = "";
    [SpoField(3)][SpoPrecision(18, 4)] public decimal Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }
    [SpoField(4)] public Guid? ParentId { get => field; set => SetPropertyValue(nameof(ParentId), ref field, value); }
}

[SpoEntity("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c52")]
public partial class ConstraintParent : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class ConstraintViolationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ConstraintItem.SpoMetadata, ConstraintParent.SpoMetadata];
}

public abstract class ConstraintViolationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string HostilePayload = "evil'; DROP TABLE \"ConstraintItem\"; --";

    private void CreateTables(bool withCheck = false, bool withFk = false, bool deferredFk = false)
    {
        Db.Execute(Db.Ddl("""
            CREATE TABLE "ConstraintParent" (
                "Id" BLOB NOT NULL PRIMARY KEY,
                "Name" TEXT NOT NULL,
                "CreatedAt" TICKS NOT NULL,
                "ModifiedAt" TICKS NOT NULL,
                "IsDeleted" BOOL NOT NULL,
                "DeletedAt" TICKS,
                "Version" INTEGER NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "DeletedBy" TEXT250
            );
            """));

        var fkClause = withFk
            ? (deferredFk
                ? ", CONSTRAINT \"fk_item_parent\" FOREIGN KEY (\"ParentId\") REFERENCES \"ConstraintParent\" (\"Id\") DEFERRABLE INITIALLY DEFERRED"
                : ", CONSTRAINT \"fk_item_parent\" FOREIGN KEY (\"ParentId\") REFERENCES \"ConstraintParent\" (\"Id\")")
            : "";

        var checkClause = withCheck
            ? ", CONSTRAINT \"ck_item_price\" CHECK (\"Price\" >= 0)"
            : "";

        Db.Execute(Db.Ddl($"""
            CREATE TABLE "ConstraintItem" (
                "Id" BLOB NOT NULL PRIMARY KEY,
                "Sku" TEXT NOT NULL,
                "RequiredName" TEXT NOT NULL,
                "Price" DECIMAL NOT NULL,
                "ParentId" BLOB,
                "CreatedAt" TICKS NOT NULL,
                "ModifiedAt" TICKS NOT NULL,
                "IsDeleted" BOOL NOT NULL,
                "DeletedAt" TICKS,
                "Version" INTEGER NOT NULL, "CreatedBy" TEXT250, "ModifiedBy" TEXT250, "DeletedBy" TEXT250
                {fkClause}
                {checkClause}
            );
            """));

        Db.Execute("""
            CREATE UNIQUE INDEX "ux_constraint_item_sku" ON "ConstraintItem" ("Sku");
            """);
    }

    private ISpoObjectSpace Open() =>
        new SpoModelBuilder()
            .AddModule<ConstraintViolationModule>()
            .UseSchemaMode(SpoSchemaMode.CheckOnly)
            .Build(NewProvider())
            .OpenObjectSpace(Db);

    private static void AssertNoPayloadLeak(SpoConstraintViolationException ex, string payload)
    {
        Assert.DoesNotContain(payload, ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP TABLE", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(";", ex.Message, StringComparison.OrdinalIgnoreCase);

        if (ex.Table is not null)
            Assert.DoesNotContain(payload, ex.Table, StringComparison.OrdinalIgnoreCase);
        if (ex.Constraint is not null)
            Assert.DoesNotContain(payload, ex.Constraint, StringComparison.OrdinalIgnoreCase);
        foreach (var col in ex.Columns)
            Assert.DoesNotContain(payload, col, StringComparison.OrdinalIgnoreCase);
        if (ex.Entity is not null)
            Assert.DoesNotContain(payload, ex.Entity, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(payload, ex.Code, StringComparison.OrdinalIgnoreCase);
    }

    [ConformanceFact]
    public void DuplicateUniqueIndexThrowsSpoUniqueViolationException()
    {
        CreateTables();
        using (var seed = Open())
        {
            var constraintItem = seed.CreateObject<ConstraintItem>();
            constraintItem.Sku = "SKU-1";
            constraintItem.RequiredName = "Item 1";
            constraintItem.Price = 10m;
            seed.CommitChanges();
        }

        using (var clash = Open())
        {
            var item2 = clash.CreateObject<ConstraintItem>();
            item2.Sku = "SKU-1";
            item2.RequiredName = HostilePayload;
            item2.Price = 20m;
            var ex = Assert.Throws<SpoUniqueViolationException>(() => clash.CommitChanges());

            Assert.Equal(SpoUniqueViolationException.ErrorCode, ex.Code);
            Assert.Equal("SPO1028", ex.Code);
            Assert.Equal("ConstraintItem", ex.Table);
            Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
            Assert.NotNull(ex.InnerException);
            Assert.True(ex.Constraint == "ux_constraint_item_sku" || ex.Columns.Contains("Sku"));
            AssertNoPayloadLeak(ex, HostilePayload);

            // Rollback verified: only the seed item is in the database
            Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ConstraintItem\"")));

            // Tracking state unchanged: item2 is still dirty in clash
            Assert.Equal(HostilePayload, item2.RequiredName);
        }
    }

    [ConformanceFact]
    public void UniqueViolationOnUpdateThrowsSpoUniqueViolationException()
    {
        CreateTables();
        Guid id1, id2;
        using (var seed = Open())
        {
            var constraintItem = seed.CreateObject<ConstraintItem>();
            constraintItem.Sku = "SKU-A";
            constraintItem.RequiredName = "Item A";
            constraintItem.Price = 10m;
            id1 = constraintItem.Id;
            var constraintItem2 = seed.CreateObject<ConstraintItem>();
            constraintItem2.Sku = "SKU-B";
            constraintItem2.RequiredName = "Item B";
            constraintItem2.Price = 20m;
            id2 = constraintItem2.Id;
            seed.CommitChanges();
        }

        using (var space = Open())
        {
            var item2 = space.GetObjectByKey<ConstraintItem>(id2)!;
            item2.Sku = "SKU-A";
            item2.RequiredName = HostilePayload;
            var ex = Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());

            Assert.Equal(SpoUniqueViolationException.ErrorCode, ex.Code);
            Assert.Equal("ConstraintItem", ex.Table);
            Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
            Assert.NotNull(ex.InnerException);
            AssertNoPayloadLeak(ex, HostilePayload);

            // Rollback: SKU-B was not updated in the database
            using (var verify = Open())
            {
                var loaded = verify.GetObjectByKey<ConstraintItem>(id2)!;
                Assert.Equal("SKU-B", loaded.Sku);
            }
        }
    }

    [ConformanceFact]
    public void MissingParentWithForeignKeysOnThrowsSpoForeignKeyViolationException()
    {
        CreateTables(withFk: true);
        using var space = Open();
        var item = space.CreateObject<ConstraintItem>();
        item.Sku = "SKU-FK";
        item.RequiredName = HostilePayload;
        item.Price = 15m;
        item.ParentId = Guid.NewGuid();
        var ex = Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());

        Assert.Equal(SpoForeignKeyViolationException.ErrorCode, ex.Code);
        Assert.Equal("SPO1029", ex.Code);
        Assert.Equal("ConstraintItem", ex.Table);
        Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
        Assert.NotNull(ex.InnerException);
        AssertNoPayloadLeak(ex, HostilePayload);

        // Rollback verified
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ConstraintItem\"")));

        // Tracking state unchanged
        Assert.Equal(HostilePayload, item.RequiredName);
    }

    [ConformanceFact]
    public void NullIntoNotNullColumnThrowsSpoNotNullViolationException()
    {
        CreateTables();
        using var space = Open();
        var item = space.CreateObject<ConstraintItem>();
        item.Sku = "SKU-NOTNULL";
        item.RequiredName = null!;
        item.Price = 10m;
        var ex = Assert.Throws<SpoNotNullViolationException>(() => space.CommitChanges());

        Assert.Equal(SpoNotNullViolationException.ErrorCode, ex.Code);
        Assert.Equal("SPO1030", ex.Code);
        Assert.Equal("ConstraintItem", ex.Table);
        Assert.Contains("RequiredName", ex.Columns);
        Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
        Assert.NotNull(ex.InnerException);
        AssertNoPayloadLeak(ex, HostilePayload);

        // Rollback verified
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ConstraintItem\"")));
    }

    [ConformanceFact]
    public void FailedCheckConstraintThrowsSpoCheckViolationException()
    {
        CreateTables(withCheck: true);
        using var space = Open();
        var item = space.CreateObject<ConstraintItem>();
        item.Sku = HostilePayload;
        item.RequiredName = "Negative Price";
        item.Price = -5m;
        var ex = Assert.Throws<SpoCheckViolationException>(() => space.CommitChanges());

        Assert.Equal(SpoCheckViolationException.ErrorCode, ex.Code);
        Assert.Equal("SPO1031", ex.Code);
        Assert.Equal("ConstraintItem", ex.Table);
        Assert.Equal("ck_item_price", ex.Constraint);
        Assert.Equal(typeof(ConstraintItem).FullName, ex.Entity);
        Assert.NotNull(ex.InnerException);
        AssertNoPayloadLeak(ex, HostilePayload);

        // Rollback verified
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ConstraintItem\"")));
    }

    [ConformanceFact]
    public void DeferredForeignKeyAtCommitThrowsSpoForeignKeyViolationException()
    {
        CreateTables(withFk: true, deferredFk: true);
        using var space = Open();
        var item = space.CreateObject<ConstraintItem>();
        item.Sku = "SKU-DEFERRED";
        item.RequiredName = HostilePayload;
        item.Price = 10m;
        item.ParentId = Guid.NewGuid();
        var ex = Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());

        Assert.Equal(SpoForeignKeyViolationException.ErrorCode, ex.Code);
        if (ex.Table is not null)
            Assert.Equal("ConstraintItem", ex.Table);
        Assert.NotNull(ex.Columns);
        Assert.NotNull(ex.InnerException);
        AssertNoPayloadLeak(ex, HostilePayload);

        // Rollback verified: nothing written
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ConstraintItem\"")));

        // ObjectSpace is not discarded and tracking state was preserved; adding the missing parent allows SaveChanges to succeed
        var parent = space.CreateObject<ConstraintParent>(item.ParentId.Value);
        parent.Name = "Valid Parent";
        space.CommitChanges();

        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ConstraintItem\"")));
        Assert.Equal(1L, Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"ConstraintParent\"")));
    }

    [ConformanceFact]
    public void UnrelatedProviderErrorIsNotWrapped()
    {
        CreateTables();
        using var space = Open();
        // Drop a column behind the ObjectSpace's back so INSERT fails with an unrelated driver error
        Db.Execute("ALTER TABLE \"ConstraintItem\" DROP COLUMN \"Price\";");

        var constraintItem = space.CreateObject<ConstraintItem>();
        constraintItem.Sku = "SKU-X";
        constraintItem.RequiredName = "Item X";
        constraintItem.Price = 10m;
        var ex = Record.Exception(() => space.CommitChanges());

        Assert.NotNull(ex);
        Assert.False(ex is SpoConstraintViolationException, $"Expected driver exception but got {ex.GetType().Name}");
    }
}
