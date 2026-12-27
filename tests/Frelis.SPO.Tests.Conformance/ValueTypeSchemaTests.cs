using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A complex value type of a struct shape (card P1.F2b.11, D-131): required street and city, an optional note.</summary>
[SpoValueType]
public readonly record struct VtAddress(
    [property: SpoField(1), SpoMaxLength(60)] string Street,
    [property: SpoField(2)] string City,
    [property: SpoField(3)] string? Note);

/// <summary>A complex value type of a record class shape, with a member column of its own name.</summary>
[SpoValueType]
public sealed record VtGeo
{
    [SpoField(1)] public double Lat { get; init; }

    [SpoField(2), SpoColumn("Longitude")] public double Lon { get; init; }
}

/// <summary>An entity that holds a value type twice (one nullable, with a column prefix of its own) and a record class value type.</summary>
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a901")]
public partial class VtCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    private VtAddress shipTo;

    [SpoField(2)] public VtAddress ShipTo { get => GetPropertyValue(nameof(ShipTo), ref shipTo); set => SetPropertyValue(nameof(ShipTo), ref shipTo, value); }

    [SpoField(3), SpoColumn("Bill")] public VtAddress? BillTo { get => field; set => SetPropertyValue(nameof(BillTo), ref field, value); }

    [SpoField(4)] public VtGeo? Place { get => field; set => SetPropertyValue(nameof(Place), ref field, value); }
}

/// <summary>A second entity that uses the same value type.</summary>
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a902")]
public partial class VtSupplier : SPOLiteObject<Guid>
{
    [SpoField(1)] public VtAddress Office { get => field; set => SetPropertyValue(nameof(Office), ref field, value); }
}

public sealed class ValueTypeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VtCustomer.SpoMetadata, VtSupplier.SpoMetadata];
}

/// <summary>Release 1 without the optional note of the address.</summary>
public sealed class ValueTypeWithoutNoteModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ValueTypeVariants.Customer(members: m => m.Number == 3 ? null : m), ValueTypeVariants.Supplier(members: m => m.Number == 3 ? null : m)];
}

/// <summary>Release 1 that called the city member's column Town.</summary>
public sealed class ValueTypeTownModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ValueTypeVariants.Customer(members: m => m.ClrName == "City" ? ValueTypeVariants.Copy(m, column: "Town") : m), ValueTypeVariants.Supplier()];
}

/// <summary>Release 1 that called the ship-to property Destination.</summary>
public sealed class ValueTypeDestinationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ValueTypeVariants.Customer(owner: p => p.Number == 2 ? ValueTypeVariants.Copy(p, name: "Destination") : p), ValueTypeVariants.Supplier()];
}

internal static class ValueTypeVariants
{
    internal static PropertyMetadata Copy(PropertyMetadata p, string? name = null, string? column = null, ValueTypeMetadata? valueType = null) =>
        new(p.Number, name ?? p.ClrName, p.ClrType, p.IsNullable, p.EnumUnderlyingType, p.GetValue, p.SetValue, p.EnumMembers, column ?? p.ColumnName)
        {
            Precision = p.Precision,
            Scale = p.Scale,
            MaxLength = p.MaxLength,
            ValueType = valueType ?? p.ValueType,
        };

    // The entity of a release: its properties with the owner changed, and the members of every value type changed.
    private static EntityMetadata Variant(EntityMetadata m, Func<PropertyMetadata, PropertyMetadata>? owner, Func<PropertyMetadata, PropertyMetadata?>? members)
    {
        PropertyMetadata Change(PropertyMetadata p)
        {
            var changed = owner is null ? p : owner(p);
            return changed.ValueType is { } valueType && members is not null
                ? Copy(changed, valueType: new ValueTypeMetadata(valueType.ClrType, valueType.Members.Select(members).OfType<PropertyMetadata>()))
                : changed;
        }

        return new EntityMetadata(m.Id, m.ClrName, m.Properties.Select(Change), m.CreateInstance, m.TableName, m.BaseObject, m.TablePrefix) { Associations = m.Associations };
    }

    internal static EntityMetadata Customer(Func<PropertyMetadata, PropertyMetadata>? owner = null, Func<PropertyMetadata, PropertyMetadata?>? members = null) =>
        Variant(VtCustomer.SpoMetadata, owner, members);

    internal static EntityMetadata Supplier(Func<PropertyMetadata, PropertyMetadata>? owner = null, Func<PropertyMetadata, PropertyMetadata?>? members = null) =>
        Variant(VtSupplier.SpoMetadata, owner, members);
}

/// <summary>
/// The schema and the migrations of complex value types (card P1.F2b.11, D-131): the columns of the members, their names under each naming
/// convention, nullable and required forms, a snapshot that identifies a member column by (owner field number, member field number), and what
/// <c>CheckOnly</c> reports.
/// </summary>
public abstract class ValueTypeSchemaTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private sealed class Replay(IReadOnlyList<SpoMigrationOperation> operations) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m)
        {
            foreach (var o in operations)
            {
                _ = o.Kind switch
                {
                    SpoMigrationOperationKind.CreateTable => m.CreateTable(o.Table, o.Columns, o.KeyColumns, o.ForeignKeys, o.UniqueKeys),
                    SpoMigrationOperationKind.AddColumn => m.AddColumn(o.Table, o.Column!),
                    SpoMigrationOperationKind.RenameColumn => m.RenameColumn(o.Table, o.Name!, o.NewName!),
                    SpoMigrationOperationKind.CreateIndex when o.Condition is { } c => m.CreateIndex(o.Table, o.Name!, o.KeyColumns, c),
                    SpoMigrationOperationKind.CreateIndex => m.CreateIndex(o.Table, o.Name!, o.KeyColumns),
                    SpoMigrationOperationKind.CreateUniqueIndex => m.CreateUniqueIndex(o.Table, o.Name!, o.KeyColumns),
                    _ => throw new InvalidOperationException(o.Kind.ToString()),
                };
            }
        }
    }

    private SpoModelBuilder Current() => new SpoModelBuilder().AddModule<ValueTypeModule>();

    private SpoMigrationScaffoldResult Scaffold(SpoModelBuilder builder, string? previous, long version)
    {
        var result = SpoMigrationScaffolder.Scaffold(builder.Define(), NewProvider(), previous, new SpoMigrationScaffoldOptions { Version = version, Name = "M" + version });
        Assert.Empty(result.Refused);
        return result;
    }

    private static SpoMigrationRegistration Registration(SpoMigrationScaffoldResult result, long version) =>
        new("app", version, "M" + version, new Replay(result.Operations), null, result.LosesData);

    private SpoModel Migrating(SpoModelBuilder builder, params SpoMigrationRegistration[] migrations) =>
        builder.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations(migrations).Build(NewProvider());

    private void ReplayMatchesModel(SpoModel model) =>
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);

    private static SchemaTable Table(SpoModel model, string name) => model.Schema.Tables.Single(t => t.Name == name);

    private SpoMigrationScaffoldResult Install(SpoModelBuilder release1)
    {
        var first = Scaffold(release1, null, 1);
        Db.ApplyMigrations(release1.UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([Registration(first, 1)]).Build(NewProvider()));
        return first;
    }

    [ConformanceFact]
    public void EveryMemberIsAColumnNamedByItsPropertyAndItsMemberInTheOrderOfTheNumbers()
    {
        var customer = Table(Current().Build(NewProvider()), "VtCustomer");

        Assert.Equal(["Id", "Name", "ShipTo_Street", "ShipTo_City", "ShipTo_Note", "Bill_Street", "Bill_City", "Bill_Note", "Place_Lat", "Place_Longitude"],
            customer.Columns.Select(c => c.Name));
        Assert.Equal(["Id"], customer.PrimaryKey);
    }

    [ConformanceFact]
    public void ARequiredPropertyKeepsTheNullabilityOfItsMembersAndANullableOneMakesEveryMemberColumnNullable()
    {
        var customer = Table(Current().Build(NewProvider()), "VtCustomer");

        Assert.Equal(
            [false, false, true, true, true, true, true, true],
            new[] { "ShipTo_Street", "ShipTo_City", "ShipTo_Note", "Bill_Street", "Bill_City", "Bill_Note", "Place_Lat", "Place_Longitude" }
                .Select(name => customer.Columns.Single(c => c.Name == name).IsNullable));
        Assert.Equal(SpoStorageType.Double, customer.Columns.Single(c => c.Name == "Place_Lat").StorageType);
        Assert.Equal(60, customer.Columns.Single(c => c.Name == "ShipTo_Street").MaxLength);
        Assert.Equal(60, customer.Columns.Single(c => c.Name == "Bill_Street").MaxLength);
    }

    [ConformanceTheory]
    [InlineData(SpoNamingConvention.None, "ShipTo_Street", "Bill_City", "Place_Longitude")]
    [InlineData(SpoNamingConvention.SnakeCase, "ship_to_street", "Bill_city", "place_Longitude")]
    [InlineData(SpoNamingConvention.LowerCase, "shipto_street", "Bill_city", "place_Longitude")]
    public void TheNamingConventionAppliesToThePropertyAndTheMemberAndAnExplicitColumnNameIsTakenAsItIs(SpoNamingConvention convention, string first, string second, string third)
    {
        var table = Table(Current().UseNamingConvention(convention).Build(NewProvider()), convention == SpoNamingConvention.None ? "VtCustomer" : convention == SpoNamingConvention.SnakeCase ? "vt_customer" : "vtcustomer");

        foreach (var column in new[] { first, second, third })
            Assert.Contains(table.Columns, c => c.Name == column);
    }

    [ConformanceFact]
    public void TheSameValueTypeInAnotherEntityGetsItsOwnColumns()
    {
        var supplier = Table(Current().Build(NewProvider()), "VtSupplier");

        Assert.Equal(["Id", "Office_Street", "Office_City", "Office_Note"], supplier.Columns.Select(c => c.Name));
    }

    [ConformanceFact]
    public void TheMetadataRecordsTheValueTypeItsMembersAndOneSlotPerMember()
    {
        var customer = VtCustomer.SpoMetadata;
        var shipTo = customer.Properties.Single(p => p.ClrName == "ShipTo");

        Assert.Equal(typeof(VtAddress), shipTo.ValueType!.ClrType);
        Assert.Equal([1, 2, 3], shipTo.ValueType.Members.Select(m => m.Number));
        Assert.Equal(["Street", "City", "Note"], shipTo.ValueType.Members.Select(m => m.ClrName));
        Assert.Equal("Bill", customer.Properties.Single(p => p.ClrName == "BillTo").ColumnName);
        Assert.Equal("Longitude", customer.Properties.Single(p => p.ClrName == "Place").ValueType!.Members.Single(m => m.ClrName == "Lon").ColumnName);
        // Id 0, Name 1, ShipTo 2 to 4, BillTo 5 to 7, Place 8 and 9.
        Assert.Equal([0, 1, 2, 5, 8], customer.Rows!.Slots);
    }

    [ConformanceFact]
    public void TheWholeModelFromNothingReplaysToTheModelAndASecondScaffoldIsEmpty()
    {
        var create = Scaffold(Current(), null, 1);

        ReplayMatchesModel(Migrating(Current(), Registration(create, 1)));
        Assert.False(Scaffold(Current(), create.Snapshot, 2).HasChanges);
    }

    [ConformanceFact]
    public void AddingAMemberAddsItsColumnToEveryTableThatHoldsTheValueType()
    {
        var first = Scaffold(new SpoModelBuilder().AddModule<ValueTypeWithoutNoteModule>(), null, 1);

        var change = Scaffold(Current(), first.Snapshot, 2);

        var added = change.Operations.Where(o => o.Kind == SpoMigrationOperationKind.AddColumn).Select(o => (o.Table, o.Column!.Name, o.Column.IsNullable)).ToList();
        Assert.Equal(
            [("VtCustomer", "ShipTo_Note", true), ("VtCustomer", "Bill_Note", true), ("VtSupplier", "Office_Note", true)],
            added.OrderBy(a => a.Table, StringComparer.Ordinal).ThenBy(a => a.Name == "Bill_Note" ? 1 : 0));
        ReplayMatchesModel(Migrating(Current(), Registration(first, 1), Registration(change, 2)));
    }

    [ConformanceFact]
    public void RenamingAMemberColumnIsAColumnRenameInEveryUse()
    {
        var first = Scaffold(new SpoModelBuilder().AddModule<ValueTypeTownModule>(), null, 1);

        var change = Scaffold(Current(), first.Snapshot, 2);

        Assert.Equal(
            [("ShipTo_Town", "ShipTo_City"), ("Bill_Town", "Bill_City")],
            change.Operations.Where(o => o.Kind == SpoMigrationOperationKind.RenameColumn).Select(o => (o.Name!, o.NewName!)));
        Assert.DoesNotContain(change.Operations, o => o.Kind is SpoMigrationOperationKind.AddColumn or SpoMigrationOperationKind.DropColumn);
        ReplayMatchesModel(Migrating(Current(), Registration(first, 1), Registration(change, 2)));
    }

    [ConformanceFact]
    public void RenamingTheOwnerPropertyRenamesTheColumnsOfAllItsMembers()
    {
        var first = Scaffold(new SpoModelBuilder().AddModule<ValueTypeDestinationModule>(), null, 1);

        var change = Scaffold(Current(), first.Snapshot, 2);

        Assert.Equal(
            [("Destination_Street", "ShipTo_Street"), ("Destination_City", "ShipTo_City"), ("Destination_Note", "ShipTo_Note")],
            change.Operations.Where(o => o.Kind == SpoMigrationOperationKind.RenameColumn).Select(o => (o.Name!, o.NewName!)));
        ReplayMatchesModel(Migrating(Current(), Registration(first, 1), Registration(change, 2)));
    }

    [ConformanceFact]
    public void CheckOnlyNamesAMemberColumnTheDatabaseLacks()
    {
        Install(new SpoModelBuilder().AddModule<ValueTypeWithoutNoteModule>());
        var before = Db.SchemaFingerprint();

        var error = Assert.Throws<SpoSchemaMismatchException>(() => Open(Current().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())));

        Assert.Equal(
            [("VtCustomer", "ShipTo_Note"), ("VtCustomer", "Bill_Note"), ("VtSupplier", "Office_Note")],
            error.Differences.Where(d => d.Kind == SpoSchemaMismatchKind.MissingColumn).Select(d => (d.Table!, d.Column!)).OrderBy(d => d.Item1, StringComparer.Ordinal).ThenBy(d => d.Item2 == "Bill_Note" ? 1 : 0));
        Assert.Equal(before, Db.SchemaFingerprint());
    }
}
