using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// Reading, writing and tracking of complex value types (card P1.F2b.12, D-131): the member columns round-trip through the typed row code,
/// only a changed member is written, an equal value is no change, and the original value is the whole value.
/// </summary>
public abstract class ValueTypeTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<ValueTypeModule>().Build(NewProvider());

    private static readonly VtAddress Home = new("1 Main St", "Zagreb", "gate code 7");

    private static VtCustomer Get(ISpoObjectSpace space, Guid id) => space.GetObjectByKey<VtCustomer>(id) ?? throw new InvalidOperationException("The customer was not found.");

    private Guid Insert(Action<VtCustomer> fill)
    {
        using var space = Open(Model());
        var customer = space.CreateObject<VtCustomer>();
        customer.Name = "A";
        fill(customer);
        space.CommitChanges();
        return customer.Id;
    }

    [ConformanceFact]
    public void AValueOfEveryUseRoundTripsThroughInsertAndLoad()
    {
        var id = Insert(c => (c.ShipTo, c.BillTo, c.Place) = (Home, new VtAddress("2 Side St", "Split", null), new VtGeo { Lat = 45.5, Lon = 16.25 }));

        using var space = Open(Model());
        var loaded = Get(space, id);

        Assert.Equal(Home, loaded.ShipTo);
        Assert.Equal(new VtAddress("2 Side St", "Split", null), loaded.BillTo);
        Assert.Equal(new VtGeo { Lat = 45.5, Lon = 16.25 }, loaded.Place);
    }

    [ConformanceFact]
    public void ANullablePropertyThatWasNeverSetReadsAsNullAndASetOneBackToNullIsStoredAsAllNull()
    {
        var id = Insert(c => c.ShipTo = Home);
        var place = new VtGeo { Lat = 45.5, Lon = 16.25 };
        using (var space = Open(Model()))
        {
            var loaded = Get(space, id);
            Assert.Null(loaded.BillTo);
            Assert.Null(loaded.Place);
            loaded.BillTo = new VtAddress("x", "y", "z");
            loaded.Place = place;
            space.CommitChanges();
        }
        Assert.Equal("y", Db.Rows($"SELECT \"Bill_City\" FROM \"VtCustomer\"")[0][0]);

        using (var space = Open(Model()))
        {
            var loaded = Get(space, id);
            Assert.Equal(place, loaded.Place);
            loaded.Place = place with { };
            Assert.False(space.IsModified);
            loaded.BillTo = null;
            loaded.Place = null;
            space.CommitChanges();
        }
        Assert.Equal([null, null, null], Db.Rows($"SELECT \"Bill_Street\", \"Bill_City\", \"Bill_Note\" FROM \"VtCustomer\"")[0]);
        using var check = Open(Model());
        Assert.Equal([null, null], Db.Rows("SELECT \"Place_Lat\", \"Place_Longitude\" FROM \"VtCustomer\"")[0]);
        Assert.Null(Get(check, id).BillTo);
        Assert.Null(Get(check, id).Place);
    }

    [ConformanceFact]
    public void AReadGrantCannotMaterializeAPartiallyWithheldValue()
    {
        var id = Insert(c => c.ShipTo = Home);
        var model = new SpoModelBuilder().AddModule<ValueTypeModule>()
            .UseFieldAccess(new DenyCityRead()).Build(NewProvider());
        using var space = Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "reader"));

        var refusal = Assert.Throws<SpoObjectSpaceException>(() => Get(space, id));

        Assert.Equal(SpoObjectSpaceException.FieldAccessRequired, refusal.Code);
    }

    private sealed class DenyCityRead : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            type.Id == VtCustomer.SpoMetadata.Id && field.ClrName == "ShipTo.City" && operation == SpoOperation.Read
                ? SpoFieldGrant.Denied
                : SpoFieldGrant.Granted;
    }

    [ConformanceFact]
    public void AnEqualValueIsNoChangeAndOneMemberChangeWritesOnlyThatColumn()
    {
        var id = Insert(c => c.ShipTo = Home);
        using var space = Open(Model());
        var customer = Get(space, id);

        customer.ShipTo = new VtAddress("1 Main St", "Zagreb", "gate code 7");
        Assert.False(space.IsModified);

        customer.ShipTo = Home with { City = "Rijeka" };
        Assert.True(space.IsModifiedObject(customer));
        // The original value is the whole value as it was loaded.
        Assert.Equal(Home, space.GetOriginalValue(customer, nameof(VtCustomer.ShipTo)));
        space.CommitChanges();

        // Another column of the same value type was not touched: the old note is still there.
        var row = Db.Rows($"SELECT \"ShipTo_Street\", \"ShipTo_City\", \"ShipTo_Note\" FROM \"VtCustomer\"")[0];
        Assert.Equal(["1 Main St", "Rijeka", "gate code 7"], row);
    }

    [ConformanceFact]
    public void AMemberChangeThatIsUndoneBeforeTheCommitLeavesTheRowAsItWas()
    {
        var id = Insert(c => c.ShipTo = Home);
        using var space = Open(Model());
        var customer = Get(space, id);

        customer.ShipTo = Home with { City = "Rijeka" };
        customer.ShipTo = Home;
        space.CommitChanges();

        Assert.Equal(["1 Main St", "Zagreb", "gate code 7"], Db.Rows("SELECT \"ShipTo_Street\", \"ShipTo_City\", \"ShipTo_Note\" FROM \"VtCustomer\"")[0]);
    }

    [ConformanceFact]
    public void RollbackRestoresTheWholeValue()
    {
        var id = Insert(c => (c.ShipTo, c.BillTo) = (Home, Home));
        using var space = Open(Model());
        var customer = Get(space, id);

        customer.ShipTo = new VtAddress("other", "other", null);
        customer.BillTo = null;
        space.Rollback();

        Assert.Equal(Home, customer.ShipTo);
        Assert.Equal(Home, customer.BillTo);
    }

    [ConformanceFact]
    public void OneChangedMemberIsOneColumnInTheUpdateStatement()
    {
        var id = Insert(c => c.ShipTo = Home);
        var trace = new RecordingTrace();
        using var space = Open(new SpoModelBuilder().AddModule<ValueTypeModule>().UseTrace(trace).Build(NewProvider()));
        Get(space, id).ShipTo = Home with { City = "Rijeka" };
        trace.Clear();
        space.CommitChanges();

        var update = Assert.Single(trace.Entries, e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Update }).Command!;
        // Quotes and parameter markers differ by provider; the statement is the table, one column and the key.
        var shape = System.Text.RegularExpressions.Regex.Replace(update.Sql.Replace("\"", "").Replace("[", "").Replace("]", "").Replace("`", ""), @"[@$:]\w+", "?");
        Assert.Matches(@"^UPDATE (\w+\.)?VtCustomer SET ShipTo_City = \? WHERE Id = \?$", shape);
    }

    [ConformanceFact]
    public void AWholeValueThatHasNoSingleColumnIsRefusedInSortAndGroupAndOrdering()
    {
        Insert(c => c.ShipTo = Home);
        using var space = Open(Model());

        // A whole value is one thing only in a comparison for equality, a null test and a projection (SPO1013, never client-side evaluation).
        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<VtCustomer>().OrderBy(c => c.ShipTo).ToList());
        Assert.Equal("SPO1013", refused.Code);
        Assert.Contains("ShipTo", refused.Message, StringComparison.Ordinal);
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<VtCustomer>().GroupBy(c => c.ShipTo).Select(g => g.Count()).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<VtCustomer>().Where(c => c.Place!.Lat > 0 && c.ShipTo.Equals(Home)).ToList());
    }

    [ConformanceFact]
    public void HostileTextInAMemberStaysData()
    {
        const string hostile = "x'); DROP TABLE \"VtCustomer\"; --";
        var id = Insert(c => c.ShipTo = new VtAddress(hostile, "%_\\", null));

        using var space = Open(Model());
        Assert.Equal(new VtAddress(hostile, "%_\\", null), Get(space, id).ShipTo);
    }
}

/// <summary>The root of a hierarchy whose classes hold value types.</summary>
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a911")]
public abstract partial class VtDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

/// <summary>A parent-table class with a value type: its member columns are in the root's table.</summary>
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a912"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class VtInvoice : VtDocument
{
    [SpoField(2)] public VtAddress ShipTo { get => field; set => SetPropertyValue(nameof(ShipTo), ref field, value); }
}

/// <summary>An own-table class with a value type: its member columns are in its own table.</summary>
[SpoEntity("5b8c9d21-3e4f-4a61-9b72-c3d4e5f6a913"), SpoMapInheritance(SpoInheritance.OwnTable)]
public sealed partial class VtTransfer : VtDocument
{
    [SpoField(3)] public VtAddress? Bank { get => field; set => SetPropertyValue(nameof(Bank), ref field, value); }
}

public sealed class ValueTypeHierarchyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VtDocument.SpoMetadata, VtInvoice.SpoMetadata, VtTransfer.SpoMetadata];
}

/// <summary>A value type on a class of a hierarchy, in the parent table and in an own table (card P1.F2b.12).</summary>
public abstract class ValueTypeHierarchyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private SpoModel Model() => new SpoModelBuilder().AddModule<ValueTypeHierarchyModule>().Build(NewProvider());

    [ConformanceFact]
    public void AValueTypeOnAParentTableClassAndOnAnOwnTableClassRoundTripsAndUpdatesByMember()
    {
        var home = new VtAddress("1 Main St", "Zagreb", "gate");
        var invoiceId = Guid.Empty;
        var transferId = Guid.Empty;
        using (var space = Open(Model()))
        {
            var invoice = space.CreateObject<VtInvoice>();
            (invoice.Number, invoice.ShipTo) = ("I-1", home);
            var transfer = space.CreateObject<VtTransfer>();
            (transfer.Number, transfer.Bank) = ("T-1", home);
            space.CommitChanges();
            (invoiceId, transferId) = (invoice.Id, transfer.Id);
        }

        using (var space = Open(Model()))
        {
            var invoice = space.GetObjectByKey<VtInvoice>(invoiceId) ?? throw new InvalidOperationException("The invoice was not found.");
            var transfer = space.GetObjectByKey<VtTransfer>(transferId) ?? throw new InvalidOperationException("The transfer was not found.");
            Assert.Equal(home, invoice.ShipTo);
            Assert.Equal(home, transfer.Bank);
            invoice.ShipTo = home with { City = "Rijeka" };
            transfer.Bank = null;
            space.CommitChanges();
        }

        using var check = Open(Model());
        Assert.Equal(home with { City = "Rijeka" }, check.GetObjectByKey<VtInvoice>(invoiceId)?.ShipTo);
        Assert.Null(check.GetObjectByKey<VtTransfer>(transferId)?.Bank);
    }
}
