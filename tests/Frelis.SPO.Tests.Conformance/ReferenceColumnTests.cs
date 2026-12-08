using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>The order table as an older version of the model had it: only the customer reference.</summary>
[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f11", Table = "RqOrder")]
public partial class RqOrderNarrow : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("RqOrderNarrow-Customer")] public partial RqCustomer Customer { get; set; }
}

public sealed class ReferenceNarrowModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RqCustomer.SpoMetadata, RqOrderNarrow.SpoMetadata];
}

[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f21")]
public partial class MrOwner : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Label { get => field; set => SetPropertyValue(nameof(Label), ref field, value); } = "";
}

[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f22")]
public partial class MrItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("MrItem-Owner")] public partial MrOwner? Owner { get; set; }
}

/// <summary>
/// The item after its reference was renamed: the same table and the same field number, another property and column name. (In an
/// application it is the same class with the same entity id; two classes of one project cannot share an id, so this one has its own.)
/// </summary>
[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f24", Table = "MrItem")]
public partial class MrItemRenamed : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("MrItem-Owner")] public partial MrOwner? Keeper { get; set; }
}

/// <summary>One-to-one: a badge belongs to one owner, and an owner has at most one badge.</summary>
[SpoEntity("5e1d2a90-3b7c-4d5e-8f60-6b2c3d4e5f23")]
public partial class MrBadge : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("MrBadge-Owner", Unique = true)] public partial MrOwner Owner { get; set; }
}

public sealed class MigratedReferenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MrOwner.SpoMetadata, MrItem.SpoMetadata];
}

public sealed class RenamedReferenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MrOwner.SpoMetadata, MrItemRenamed.SpoMetadata];
}

public sealed class BadgeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [MrOwner.SpoMetadata, MrBadge.SpoMetadata];
}

/// <summary>
/// The column of a reference (D-83, card P1.F5c.1b): the target's key storage type, nullable as the property, a foreign key without
/// <c>ON DELETE</c>, a plain index, a unique key for one-to-one; what <c>CheckOnly</c> asks for; adding and renaming it by migration.
/// </summary>
public abstract class ReferenceColumnTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    private static SpoMigrationRegistration Reg(long version, Action<SpoMigrationBuilder> up) =>
        new("app", version, $"M{version}", new Ops(up), null, false);

    private SpoModel Model<TModule>(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck, params SpoMigrationRegistration[] migrations)
        where TModule : ISpoModule, new() =>
        new SpoModelBuilder().AddModule<TModule>().UseMigrations(migrations).UseSchemaMode(mode).Build(NewProvider());

    // A provider that owns its connection source takes no connection string (PostgreSQL); the others take the test database's.
    private string? Source => NewProvider().HasConnectionSource ? null : Db.ConnectionString;

    private static SchemaColumn Column(SchemaTable table, string name) => table.Columns.Single(c => c.Name == name);

    // A migration that creates one of the model's tables from the model's own table, minus the columns the test leaves out.
    private static void CreateTable(SpoMigrationBuilder m, SpoModel model, string name, Func<SchemaColumn, bool>? keep = null)
    {
        var table = model.Schema.Tables.Single(t => t.Name == name);
        m.CreateTable(table.Name, table.Columns.Where(c => keep?.Invoke(c) ?? true)
            .Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable) { MaxLength = c.MaxLength, Format = c.StorageType == SpoStorageType.Guid ? c.GuidFormat.ToString() : null }),
            table.PrimaryKey);
    }

    private static SpoMigrationColumn GuidColumn(SpoModel model, string name) =>
        new(name, SpoStorageType.Guid, true) { Format = Column(model.Schema.Tables.Single(t => t.Name == "MrOwner"), "Id").GuidFormat.ToString() };

    [ConformanceFact]
    public void AReferenceIsOneColumnWithTheTargetsKeyTypeAndTheNullabilityOfTheProperty()
    {
        var order = Model<ReferenceModule>().Schema.Tables.Single(t => t.Name == "RqOrder");

        Assert.Equal((SpoStorageType.Guid, false), (Column(order, "Customer").StorageType, Column(order, "Customer").IsNullable));
        Assert.Equal((SpoStorageType.String, true), (Column(order, "Region").StorageType, Column(order, "Region").IsNullable));
        Assert.Equal((SpoStorageType.Int32, true), (Column(order, "Rank").StorageType, Column(order, "Rank").IsNullable));
        Assert.Equal((SpoStorageType.Int64, true), (Column(order, "Ledger").StorageType, Column(order, "Ledger").IsNullable));
        // The key properties are views: they have no column.
        Assert.DoesNotContain(order.Columns, c => c.Name is "CustomerId" or "RegionCode" or "RankId" or "LedgerId");
    }

    [ConformanceFact]
    public void AReferenceColumnHasAForeignKeyToTheTargetsIdAndAPlainIndex()
    {
        var schema = Model<ReferenceModule>().Schema;
        var order = schema.Tables.Single(t => t.Name == "RqOrder");

        Assert.Equal(
            [("Customer", "RqCustomer"), ("Region", "RqRegion"), ("Rank", "RqRank"), ("Ledger", "RqLedger")],
            order.ForeignKeys.Select(k => (k.Columns.Single(), k.ReferencedTable)));
        Assert.All(order.ForeignKeys, k => Assert.Equal(["Id"], k.ReferencedColumns));
        Assert.Equal(
            [("ix_RqOrder_Customer", "Customer"), ("ix_RqOrder_Region", "Region"), ("ix_RqOrder_Rank", "Rank"), ("ix_RqOrder_Ledger", "Ledger")],
            order.Indexes.Select(i => (i.Name, i.Columns.Single())));
        Assert.All(order.Indexes, i => Assert.False(i.IsUnique));
        Assert.Empty(order.UniqueKeys);

        // One-to-one: the index is unique (P1.F8.2a: a unique index, no longer a UNIQUE clause of the table).
        var passport = schema.Tables.Single(t => t.Name == "RqPassport");
        Assert.Empty(passport.UniqueKeys);
        var unique = Assert.Single(passport.Indexes);
        Assert.Equal(("ux_RqPassport_Customer", true), (unique.Name, unique.IsUnique));
        Assert.Equal(["Customer"], unique.Columns);
        Assert.Equal("RqCustomer", Assert.Single(passport.ForeignKeys).ReferencedTable);
    }

    [ConformanceFact]
    public void ACreatedSchemaHoldsTheColumnsAndPassesCheckOnly()
    {
        Open(Model<ReferenceModule>()).Dispose();

        Assert.Contains("Customer", Db.ColumnNames("RqOrder"));
        Assert.Contains("Region", Db.ColumnNames("RqOrder"));
        Assert.DoesNotContain("CustomerId", Db.ColumnNames("RqOrder"));
        Open(Model<ReferenceModule>(SpoSchemaMode.CheckOnly)).Dispose();
    }

    [ConformanceFact]
    public void TheKeyOfEveryTypeIsStoredAndReadBackWithoutLoadingTheTarget()
    {
        var model = Model<ReferenceModule>();
        Guid customerId, orderId;
        using (var space = Open(model))
        {
            var customer = space.CreateObject<RqCustomer>();
            customer.Name = "Ann";
            var order = space.CreateObject<RqOrder>();
            (order.Number, order.Customer) = (1, customer);
            order.Region = space.CreateObject<RqRegion>("north");
            order.Rank = space.CreateObject<RqRank>(7);
            order.Ledger = space.CreateObject<RqLedger>(9_000_000_000L);
            space.CommitChanges();
            (customerId, orderId) = (customer.Id, order.Id);
        }

        using var read = Open(model);
        var loaded = read.GetObjectByKey<RqOrder>(orderId)!;
        Assert.Equal((customerId, "north", 7, 9_000_000_000L), (loaded.CustomerId, loaded.RegionCode, loaded.RankId, loaded.LedgerId));
        // The row gave the key only: the target is not loaded, and the key properties needed no statement for it.
        Assert.False(RqOrder.SpoMetadata.Associations.Single(a => a.Name == "Customer").GetIsLoaded(loaded));

        loaded.Region = null;
        read.CommitChanges();
        using var again = Open(model);
        Assert.Null(again.GetObjectByKey<RqOrder>(orderId)!.RegionCode);
        Assert.Null(again.GetObjectByKey<RqOrder>(orderId)!.Region);
    }

    [ConformanceFact]
    public void AKeyOfARowThatDoesNotExistViolatesTheForeignKey()
    {
        var model = Model<ReferenceModule>();
        using var space = Open(model);
        var customer = space.CreateObject<RqCustomer>();
        customer.Name = "Ann";
        var order = space.CreateObject<RqOrder>();
        (order.Number, order.Customer) = (1, customer);
        ReferenceKey.Set(order, "Region", "nowhere");

        var error = Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());
        // P1.F10.2: a database that reports the constraint reports the convention name; SQLite reports none, and the table has four
        // foreign keys, so the model cannot tell which one failed.
        Assert.True(error.Constraint is null or "fk_RqOrder_Region", error.Constraint);
    }

    [ConformanceFact]
    public void CheckOnlyAcceptsAForeignKeyWithAnotherNameAndTheSameShape()
    {
        using (Open(Model<ReferenceModule>())) { }
        Db.RenameForeignKey("RqPassport", "fk_RqPassport_Customer", "RqPassport_Customer_fkey");

        // The schema check compares a foreign key by shape, never by name: an adopted or older database names its constraints its own way.
        using var space = Open(Model<ReferenceModule>(SpoSchemaMode.CheckOnly));
        var passport = space.CreateObject<RqPassport>();
        ReferenceKey.Set(passport, "Customer", Guid.NewGuid());
        var error = Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());
        // The renamed key is still enforced. A database that reports names reports its own; SQLite reports none, so the model's name stands.
        Assert.True(error.Constraint is "RqPassport_Customer_fkey" or "fk_RqPassport_Customer", error.Constraint);
    }

    [ConformanceFact]
    public void AViolatedForeignKeyIsNamedByTheConventionOnEveryProvider()
    {
        var model = Model<ReferenceModule>();
        Assert.Equal("fk_RqPassport_Customer", model.Schema.Tables.Single(t => t.Name == "RqPassport").ForeignKeys.Single().Name);
        using var space = Open(model);
        var passport = space.CreateObject<RqPassport>();
        ReferenceKey.Set(passport, "Customer", Guid.NewGuid());

        var error = Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());

        Assert.Equal(("fk_RqPassport_Customer", "RqPassport"), (error.Constraint, error.Table));
    }

    [ConformanceFact]
    public void AOneToOneReferenceAllowsOneRowPerTargetInACreatedSchema()
    {
        var model = Model<BadgeModule>();
        using var space = Open(model);
        var owner = space.CreateObject<MrOwner>();
        owner.Label = "one";
        space.CreateObject<MrBadge>().Owner = owner;
        space.CommitChanges();

        space.CreateObject<MrBadge>().Owner = owner;
        Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
    }

    [ConformanceFact]
    public void CheckOnlyNamesAMissingReferenceColumn()
    {
        // The database of an older version: the order table has the customer reference only.
        Open(Model<ReferenceNarrowModule>()).Dispose();

        var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model<ReferenceModule>(SpoSchemaMode.CheckOnly)));

        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "RqOrder", "Region"), ex.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "RqOrder", "Rank"), ex.Differences);
        Assert.Contains(new SpoSchemaDifference(SpoSchemaMismatchKind.MissingColumn, "RqOrder", "Ledger"), ex.Differences);
        Assert.DoesNotContain(ex.Differences, d => d.Column == "Customer");
    }

    [ConformanceFact]
    public void CheckOnlyRequiresTheIndexOfAReferenceAndNotTheForeignKey()
    {
        // An adopted database: the tables have the columns, and nothing else.
        Db.Execute(Db.Ddl("CREATE TABLE \"MrOwner\" (\"Id\" BLOB NOT NULL, \"Label\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))"));
        Db.Execute(Db.Ddl("CREATE TABLE \"MrBadge\" (\"Id\" BLOB NOT NULL, \"Owner\" BLOB NOT NULL, PRIMARY KEY (\"Id\"))"));

        // P1.F8.2a (amends D-63): the unique index of the one-to-one reference is part of the model, so CheckOnly names it when it is missing.
        var missing = Assert.Throws<SpoSchemaMismatchException>(() => Open(Model<BadgeModule>(SpoSchemaMode.CheckOnly)).Dispose());
        Assert.Equal([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingIndex, "MrBadge") { Index = "ux_MrBadge_Owner" }], missing.Differences);
        Assert.Equal("ux_MrBadge_Owner", missing.Index);

        // With the index, and still without a foreign key, the database is accepted and the index does its work.
        Db.ApplyOperations(new Ops(m => m.CreateUniqueIndex("MrBadge", "ux_MrBadge_Owner", ["Owner"])).GetOperations());
        using var space = Open(Model<BadgeModule>(SpoSchemaMode.CheckOnly));
        var owner = space.CreateObject<MrOwner>();
        owner.Label = "one";
        space.CreateObject<MrBadge>().Owner = owner;
        space.CommitChanges();
        space.CreateObject<MrBadge>().Owner = owner;
        Assert.ThrowsAny<SpoConstraintViolationException>(() => space.CommitChanges());

        Assert.Equal(1, space.Query<MrBadge>().Count(b => b.Owner == owner));
    }

    // Release 1 has the item without an owner; release 2 adds the reference: its column with the foreign key, and its index.
    private static void ReleaseOne(SpoMigrationBuilder m, SpoModel plain)
    {
        CreateTable(m, plain, "MrOwner");
        CreateTable(m, plain, "MrItem", c => c.Name != "Owner");
    }

    private static void ReleaseTwo(SpoMigrationBuilder m, SpoModel plain) => m
        .AddColumn("MrItem", GuidColumn(plain, "Owner"), "MrOwner", "Id")
        .CreateIndex("MrItem", "ix_MrItem_Owner", ["Owner"]);

    [ConformanceFact]
    public void AMigrationThatAddsAReferenceColumnWithItsIndexReplaysToTheModel()
    {
        var plain = Model<MigratedReferenceModule>();
        var model = Model<MigratedReferenceModule>(SpoSchemaMode.Migrate, Reg(1, m => ReleaseOne(m, plain)), Reg(2, m => ReleaseTwo(m, plain)));

        SpoMigrationVerifier.ReplayMatchesModel(model, Source);

        Assert.Contains("Owner", Db.ColumnNames("MrItem"));
    }

    [ConformanceFact]
    public void AReferenceColumnAddedByAMigrationBehavesAsACreatedOne()
    {
        var plain = Model<MigratedReferenceModule>();
        Db.ApplyOperations([.. new Ops(m => ReleaseOne(m, plain)).GetOperations(), .. new Ops(m => ReleaseTwo(m, plain)).GetOperations()]);

        // The key is stored, a query compares it, and a key of no row violates the foreign key the migration added.
        using var space = Open(Model<MigratedReferenceModule>(SpoSchemaMode.CheckOnly));
        var owner = space.CreateObject<MrOwner>();
        owner.Label = "one";
        var item = space.CreateObject<MrItem>();
        (item.Name, item.Owner) = ("a", owner);
        space.CommitChanges();
        Assert.Equal(1, space.Query<MrItem>().Count(i => i.Owner == owner));

        var dangling = space.CreateObject<MrItem>();
        dangling.Name = "b";
        ReferenceKey.Set(dangling, "Owner", Guid.NewGuid());
        // A migration names the key as a created schema does (P1.F10.2).
        Assert.Equal("fk_MrItem_Owner", Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges()).Constraint);
    }

    [ConformanceFact]
    public void ARenamedReferenceKeepsItsFieldNumberAndIsARenameOfTheColumn()
    {
        var before = Model<MigratedReferenceModule>();
        var after = Model<RenamedReferenceModule>();

        // The snapshots show a rename: the same table, the same field 2 with its foreign key and index, another column name.
        var (oldItem, newItem) = (before.Snapshot.Entities.Single(e => e.Table == "MrItem"), after.Snapshot.Entities.Single(e => e.Table == "MrItem"));
        Assert.Equal(("Owner", "Keeper"), (oldItem.Fields.Single(f => f.Number == 2).Column, newItem.Fields.Single(f => f.Number == 2).Column));
        Assert.Equal(oldItem.ForeignKeys.Single().Fields, newItem.ForeignKeys.Single().Fields);
        Assert.Equal(oldItem.ForeignKeys.Single().References, newItem.ForeignKeys.Single().References);
        Assert.Equal([2], newItem.Indexes.Single());

        // And a RenameColumn takes a database from the old model to the new one, rows included.
        Guid ownerId, itemId;
        using (var space = Open(before))
        {
            var owner = space.CreateObject<MrOwner>();
            owner.Label = "one";
            var item = space.CreateObject<MrItem>();
            (item.Name, item.Owner) = ("a", owner);
            space.CommitChanges();
            (ownerId, itemId) = (owner.Id, item.Id);
        }
        // The index is named after its column, so it is dropped and created under the new name (CheckOnly requires it, P1.F8.2a).
        Db.ApplyOperations(new Ops(m => m.DropIndex("MrItem", "ix_MrItem_Owner").RenameColumn("MrItem", "Owner", "Keeper")
            .CreateIndex("MrItem", "ix_MrItem_Keeper", ["Keeper"])).GetOperations());

        using var renamed = Open(Model<RenamedReferenceModule>(SpoSchemaMode.CheckOnly));
        var loaded = renamed.Query<MrItemRenamed>().Include(i => i.Keeper).Single(i => i.Id == itemId);
        Assert.Equal(ownerId, loaded.Keeper!.Id);
    }
}
