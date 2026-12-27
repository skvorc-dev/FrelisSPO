using System.ComponentModel;
using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Associations;

#pragma warning disable SPO0047 // These tests exercise the object on its own, without an ObjectSpace: every 'new' on an entity class here is on purpose.

[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b1001")]
public partial class AssocCustomer : SPOBaseObject
{
    // D-125: only the entity's own code sets this; the tests use it where an application would have its own method.
    public Guid OwnId { get => Id; set => Id = value; }

    [SpoAssociation("AssocOrder-Customer"), SpoAggregated] public partial SpoCollection<AssocOrder> Orders { get; }
}

[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b1002")]
public partial class AssocOrder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("AssocOrder-Customer")] public partial AssocCustomer Customer { get; set; }

    [SpoKeyOf(nameof(Customer))] public partial Guid CustomerId { get; }

    [SpoField(2), SpoAssociation("AssocOrder-Shipper"), SpoColumn("ShipperKey")] public partial AssocShipper? Shipper { get; set; }

    [SpoKeyOf(nameof(Shipper))] public partial Guid? ShipperKey { get; }

    [SpoField(3), SpoAssociation("AssocOrder-Region")] public partial AssocRegion? Region { get; set; }

    [SpoKeyOf(nameof(Region))] public partial string? RegionCode { get; }

    [SpoField(4)] public string Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); } = "";
}

[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b1003")]
public partial class AssocProfile : SPOBaseObject
{
    [SpoField(1), SpoAssociation("AssocProfile-Customer", Unique = true), SpoAggregated] public partial AssocCustomer Customer { get; set; }
}

[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b1004")]
public partial class AssocShipper : SPOLiteObject<Guid>
{
    [SpoAssociation("AssocOrder-Shipper")] public partial SpoCollection<AssocOrder> Orders { get; }
}

[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b1005")]
public partial class AssocRegion : SPOLiteObject<string>
{
    [SpoAssociation("AssocOrder-Region")] public partial SpoCollection<AssocOrder> Orders { get; }
}

/// <summary>A class without any association, and with the same base class as <see cref="AssocCustomer"/>.</summary>
[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b1007")]
public partial class AssocPlain : SPOBaseObject
{
}

/// <summary>A class associated with itself: both ends of one association are on it.</summary>
[SpoEntity("6a1d0c10-2b7e-4c55-8f31-0d9a4e7b1006")]
public partial class AssocNode : SPOLiteObject<int>
{
    [SpoField(1), SpoAssociation("AssocNode-Parent")] public partial AssocNode? Parent { get; set; }

    [SpoAssociation("AssocNode-Parent")] public partial SpoCollection<AssocNode> Children { get; }
}

public sealed class AssociationMetadataTests
{
    [Theory]
    [InlineData(nameof(AssociationMetadata.SetValue))]
    [InlineData(nameof(AssociationMetadata.SetIsLoaded))]
    public void MaterializationDelegatesArePublicInfrastructureHiddenFromCompletion(string propertyName)
    {
        var property = typeof(AssociationMetadata).GetProperty(propertyName);
        Assert.NotNull(property);
        var marker = Assert.Single(property.GetCustomAttributes(typeof(EditorBrowsableAttribute), inherit: false));
        Assert.Equal(EditorBrowsableState.Never, Assert.IsType<EditorBrowsableAttribute>(marker).State);
    }

    [Fact]
    public void EntityMetadataSnapshotsTheCollectionsAssignedByTheInitializer()
    {
        var association = AssocCustomer.SpoMetadata.Associations[0];
        var index = new IndexMetadata([1]);
        var alias = new AliasMetadata("Alias", typeof(int), [], () => (AssocCustomer _) => 1);
        var filter = new GlobalFilterMetadata("Filter", false, static () => null);
        var limit = new SpoFileLimitMetadata("1MB", 0, "image/*");
        var associations = new List<AssociationMetadata> { association };
        var indexes = new List<IndexMetadata> { index };
        var aliases = new List<AliasMetadata> { alias };
        var filters = new List<GlobalFilterMetadata> { filter };
        var limits = new List<SpoFileLimitMetadata> { limit };
        var hooks = new Dictionary<SpoHookMask, SpoHookSide> { [SpoHookMask.OnSaving] = SpoHookSide.Both };

        var metadata = new EntityMetadata(AssocCustomer.SpoMetadata.Id, "Customer", [])
        {
            Associations = associations,
            Indexes = indexes,
            Aliases = aliases,
            GlobalFilters = filters,
            FileLimits = limits,
            HookSides = hooks,
        };
        associations.Clear();
        indexes.Clear();
        aliases.Clear();
        filters.Clear();
        limits.Clear();
        hooks[SpoHookMask.OnSaving] = SpoHookSide.Server;

        CheckView(association, metadata.Associations);
        CheckView(index, metadata.Indexes);
        CheckView(alias, metadata.Aliases);
        CheckView(filter, metadata.GlobalFilters);
        CheckView(limit, metadata.FileLimits);
        Assert.Equal(SpoHookSide.Both, metadata.HookSides[SpoHookMask.OnSaving]);
        var hookView = Assert.IsAssignableFrom<IDictionary<SpoHookMask, SpoHookSide>>(metadata.HookSides);
        Assert.Throws<NotSupportedException>(() => hookView.Clear());

        static void CheckView<T>(T expected, IReadOnlyList<T> result)
        {
            Assert.Equal(expected, Assert.Single(result));
            var view = Assert.IsAssignableFrom<IList<T>>(result);
            Assert.Throws<NotSupportedException>(() => view.Clear());
        }
    }

    private static AssociationMetadata Association(EntityMetadata entity, string name) => entity.Associations.Single(a => a.Name == name);

    private static PropertyMetadata Property(EntityMetadata entity, string name) => entity.Properties.Single(p => p.ClrName == name);

    // A customer as a row gives it: its collections are not loaded. (One that was never saved has nothing to load.)
    private static AssocCustomer Loaded()
    {
        var customer = new AssocCustomer();
        customer.SpoBeginLoading();
        customer.OwnId = Guid.NewGuid();
        customer.SpoEndLoading();
        return customer;
    }

    [Fact]
    public void MetadataListsEveryEndInDeclarationOrder()
    {
        Assert.Equal(["Orders"], AssocCustomer.SpoMetadata.Associations.Select(a => a.Name));
        Assert.Equal(["Customer", "Shipper", "Region"], AssocOrder.SpoMetadata.Associations.Select(a => a.Name));
        Assert.Equal(["Parent", "Children"], AssocNode.SpoMetadata.Associations.Select(a => a.Name));
    }

    [Fact]
    public void AReferenceIsDescribedByNameKindTargetAndItsOwnFieldNumber()
    {
        var customer = Association(AssocOrder.SpoMetadata, "Customer");
        Assert.Equal("AssocOrder-Customer", customer.AssociationName);
        Assert.Equal(AssociationKind.Reference, customer.Kind);
        Assert.Equal(typeof(AssocCustomer), customer.TargetClrType);
        Assert.Equal(AssocCustomer.SpoMetadata.Id, customer.TargetEntityId);
        Assert.Equal([1], customer.ForeignKeyFieldNumbers);
        Assert.False(customer.IsUnique);
        Assert.False(customer.IsAggregated);
        Assert.Equal([2], Association(AssocOrder.SpoMetadata, "Shipper").ForeignKeyFieldNumbers);
    }

    [Fact]
    public void AReferenceWithAKeyPropertyNamesIt()
    {
        Assert.Equal("CustomerId", Association(AssocOrder.SpoMetadata, "Customer").KeyPropertyName);
        Assert.Equal("ShipperKey", Association(AssocOrder.SpoMetadata, "Shipper").KeyPropertyName);
        Assert.Null(Association(AssocProfile.SpoMetadata, "Customer").KeyPropertyName);
        // The key property is a view, not a field: it has no property metadata and no column.
        Assert.DoesNotContain(AssocOrder.SpoMetadata.Properties, p => p.ClrName is "CustomerId" or "ShipperKey" or "RegionCode");
    }

    [Fact]
    public void ACollectionNamesTheFieldOfTheReferenceOnTheOtherClass()
    {
        var orders = Association(AssocCustomer.SpoMetadata, "Orders");
        Assert.Equal("AssocOrder-Customer", orders.AssociationName);
        Assert.Equal(AssociationKind.Collection, orders.Kind);
        Assert.Equal(typeof(AssocOrder), orders.TargetClrType);
        Assert.Equal(AssocOrder.SpoMetadata.Id, orders.TargetEntityId);
        Assert.Equal([1], orders.ForeignKeyFieldNumbers);
        Assert.False(orders.IsUnique);
    }

    [Fact]
    public void OneToOneAndAggregatedAreRecorded()
    {
        var profile = Association(AssocProfile.SpoMetadata, "Customer");
        Assert.True(profile.IsUnique);
        Assert.True(profile.IsAggregated);
        Assert.True(Association(AssocCustomer.SpoMetadata, "Orders").IsAggregated);
    }

    [Fact]
    public void AClassMayHoldBothEndsOfAnAssociationWithItself()
    {
        var parent = Association(AssocNode.SpoMetadata, "Parent");
        var children = Association(AssocNode.SpoMetadata, "Children");
        Assert.Equal(parent.AssociationName, children.AssociationName);
        Assert.Equal(typeof(AssocNode), children.TargetClrType);
        Assert.Equal(parent.ForeignKeyFieldNumbers, children.ForeignKeyFieldNumbers);
    }

    [Fact]
    public void AReferenceIsAFieldThatStoresTheTargetKey()
    {
        var customer = Property(AssocOrder.SpoMetadata, "Customer");
        Assert.Equal(1, customer.Number);
        Assert.Equal(typeof(Guid), customer.ClrType);
        Assert.False(customer.IsNullable);
        Assert.Equal(typeof(AssocCustomer), customer.ReferencedType);
        Assert.Null(customer.ColumnName);

        var shipper = Property(AssocOrder.SpoMetadata, "Shipper");
        Assert.True(shipper.IsNullable);
        Assert.Equal("ShipperKey", shipper.ColumnName);

        var region = Property(AssocOrder.SpoMetadata, "Region");
        Assert.Equal(typeof(string), region.ClrType);
        Assert.Equal(typeof(AssocRegion), region.ReferencedType);
        Assert.Equal(typeof(int), Property(AssocNode.SpoMetadata, "Parent").ClrType);
        Assert.Null(Property(AssocOrder.SpoMetadata, "Note").ReferencedType);
    }

    [Fact]
    public void AReferenceTakesASlotInFieldNumberOrder()
    {
        var order = new AssocOrder();
        // Slots 0–11 belong to the base class; the class's own fields follow in field-number order (D-106).
        Assert.Equal(12, order.SpoSlotOf("Customer"));
        Assert.Equal(13, order.SpoSlotOf("Shipper"));
        Assert.Equal(14, order.SpoSlotOf("Region"));
        Assert.Equal(15, order.SpoSlotOf("Note"));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15], AssocOrder.SpoMetadata.Rows!.Slots.Order());
    }

    [Fact]
    public void AnEntityWithoutAssociationsHasNone() =>
        Assert.Empty(AssocPlain.SpoMetadata.Associations);

    [Fact]
    public void ANewObjectsReferenceIsEmptyAndReadsAsNull()
    {
        var order = new AssocOrder();
        Assert.Null(order.Shipper);
        Assert.Null(order.ShipperKey);
        Assert.Equal(Guid.Empty, order.CustomerId);
        Assert.True(Association(AssocOrder.SpoMetadata, "Shipper").GetIsLoaded(order));
    }

    [Fact]
    public void ReadingAReferenceThatHoldsOnlyAKeyThrowsWithTheEntityAndProperty()
    {
        var order = new AssocOrder();
        Property(AssocOrder.SpoMetadata, "Customer").SetValue!(order, Guid.NewGuid());
        var exception = Assert.Throws<SpoNavigationNotLoadedException>(() => order.Customer);
        Assert.Equal("SPO1033", exception.Code);
        Assert.Equal("Customer", exception.Navigation);
        Assert.Contains("AssocOrder", exception.Message);
        Assert.Contains("'Customer'", exception.Message);
    }

    [Fact]
    public void ReadingAnUnloadedCollectionThrowsButTheCollectionItselfIsThere()
    {
        var customer = Loaded();
        var orders = customer.Orders;
        Assert.Same(orders, customer.Orders); // one instance per owner
        Assert.False(orders.IsLoaded);
        var exception = Assert.Throws<SpoNavigationNotLoadedException>(() => orders.Count);
        Assert.Equal("Orders", exception.Navigation);
        Assert.Contains("AssocCustomer", exception.Message);
        Assert.Throws<SpoNavigationNotLoadedException>(() => orders[0]);
        Assert.Throws<SpoNavigationNotLoadedException>(() => orders.ToList());
        Assert.Throws<SpoNavigationNotLoadedException>(() => orders.Contains(new AssocOrder()));
    }

    [Fact]
    public void SettingAReferenceStoresTheObjectAndTheKeyPropertyFollowsWithoutALoad()
    {
        var customer = new AssocCustomer { OwnId = Guid.NewGuid() };
        var order = new AssocOrder { Customer = customer };
        Assert.Same(customer, order.Customer);
        Assert.Equal(customer.Id, order.CustomerId);
        Assert.Equal(customer.Id, Property(AssocOrder.SpoMetadata, "Customer").GetValue!(order));
    }

    [Fact]
    public void SettingAReferenceFillsAnEmptyGuidKeyOfTheTarget()
    {
        var shipper = new AssocShipper();
        var order = new AssocOrder { Shipper = shipper };
        Assert.NotEqual(Guid.Empty, shipper.Id);
        Assert.Equal(shipper.Id, order.ShipperKey);
    }

    [Fact]
    public void AStringKeyIsShownByItsKeyProperty()
    {
        var order = new AssocOrder { Region = new AssocRegion { Id = "north" } };
        Assert.Equal("north", order.RegionCode);
        order.Region = null;
        Assert.Null(order.RegionCode);
    }

    [Fact]
    public void SettingAReferenceMarksItsSlotChangedAndKeepsTheOldTarget()
    {
        var first = new AssocShipper { Id = Guid.NewGuid() };
        var second = new AssocShipper { Id = Guid.NewGuid() };
        var order = new AssocOrder { Shipper = first };
        order.SpoAcceptChanges();
        var slot = order.SpoSlotOf("Shipper");
        Assert.False(order.SpoIsChanged(slot));

        order.Shipper = second;
        Assert.True(order.SpoIsChanged(slot));
        Assert.Same(first, order.SpoOldValue(slot));
        Assert.Equal(second.Id, order.ShipperKey);

        // The first change since the commit is the one that is kept.
        order.Shipper = null;
        Assert.Same(first, order.SpoOldValue(slot));
        Assert.Null(order.ShipperKey);
        Assert.Null(order.Shipper);
    }

    [Fact]
    public void AReferenceThatHoldsOnlyAKeyKeepsThatKeyAsItsOldValue()
    {
        var key = Guid.NewGuid();
        var order = new AssocOrder();
        order.SpoBeginLoading();
        Property(AssocOrder.SpoMetadata, "Shipper").SetValue!(order, key);
        order.SpoEndLoading();
        var slot = order.SpoSlotOf("Shipper");

        order.Shipper = new AssocShipper { Id = Guid.NewGuid() };
        Assert.True(order.SpoIsChanged(slot));
        Assert.Equal(key, order.SpoOldValue(slot));
    }

    [Fact]
    public void AssigningTheObjectOfTheStoredKeyIsNoChangeAndMakesTheTargetKnown()
    {
        var shipper = new AssocShipper { Id = Guid.NewGuid() };
        var order = new AssocOrder();
        order.SpoBeginLoading();
        Property(AssocOrder.SpoMetadata, "Shipper").SetValue!(order, shipper.Id);
        order.SpoEndLoading();
        Assert.False(Association(AssocOrder.SpoMetadata, "Shipper").GetIsLoaded(order));

        order.Shipper = shipper;
        Assert.False(order.SpoHasChanges);
        Assert.Same(shipper, order.Shipper);
    }

    [Fact]
    public void AssigningTheSameTargetAgainIsNoChange()
    {
        var shipper = new AssocShipper { Id = Guid.NewGuid() };
        var order = new AssocOrder { Shipper = shipper };
        order.SpoAcceptChanges();
        var raised = 0;
        order.PropertyChanged += (_, _) => raised++;
        order.Shipper = shipper;
        Assert.False(order.SpoHasChanges);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void ARealChangeRaisesTheNotificationsWithThePropertyName()
    {
        var order = new AssocOrder();
        var names = new List<string?>();
        order.PropertyChanging += (_, e) => names.Add("changing:" + e.PropertyName);
        order.PropertyChanged += (_, e) => names.Add("changed:" + e.PropertyName);
        order.Shipper = new AssocShipper { Id = Guid.NewGuid() };
        Assert.Equal(["changing:Shipper", "changed:Shipper"], names);
    }

    [Fact]
    public void SettingAnOptionalReferenceToNullClearsTheKeyAndStaysLoaded()
    {
        var order = new AssocOrder { Shipper = new AssocShipper { Id = Guid.NewGuid() } };
        order.Shipper = null;
        Assert.Null(order.ShipperKey);
        Assert.Null(order.Shipper);
        Assert.Null(Property(AssocOrder.SpoMetadata, "Shipper").GetValue!(order));
    }

    [Fact]
    public void SettingARequiredReferenceToNullIsRejected() =>
        Assert.Throws<ArgumentNullException>(() => new AssocOrder { Customer = null! });

    [Fact]
    public void TheBoxedSetterTakesAKeyATargetOrNullAndTracksTheChange()
    {
        var property = Property(AssocOrder.SpoMetadata, "Shipper");
        var order = new AssocOrder();
        var key = Guid.NewGuid();

        property.SetValue!(order, key);
        Assert.Equal(key, order.ShipperKey);
        Assert.True(order.SpoIsChanged(order.SpoSlotOf("Shipper")));
        Assert.Throws<SpoNavigationNotLoadedException>(() => order.Shipper);

        var shipper = new AssocShipper { Id = Guid.NewGuid() };
        property.SetValue!(order, shipper);
        Assert.Same(shipper, order.Shipper);

        property.SetValue!(order, null);
        Assert.Null(order.Shipper);
        Assert.Throws<ArgumentException>(() => property.SetValue!(order, "not a key of this target"));
    }

    [Fact]
    public void MetadataDelegatesLoadAndUnloadWithoutChangingTheKey()
    {
        var customer = new AssocCustomer { OwnId = Guid.NewGuid() };
        var order = new AssocOrder();
        order.SpoBeginLoading();
        Property(AssocOrder.SpoMetadata, "Customer").SetValue!(order, customer.Id);
        order.SpoEndLoading();
        var association = Association(AssocOrder.SpoMetadata, "Customer");
        Assert.False(association.GetIsLoaded(order));
        Assert.Null(association.GetValue(order));

        association.SetValue(order, customer);
        Assert.True(association.GetIsLoaded(order));
        Assert.Same(customer, order.Customer);
        Assert.Same(customer, association.GetValue(order));
        Assert.False(order.SpoHasChanges);

        association.SetIsLoaded(order, false);
        Assert.False(association.GetIsLoaded(order));
        Assert.Null(association.GetValue(order));
        Assert.Equal(customer.Id, order.CustomerId);
    }

    [Fact]
    public void ALoadThatFindsNoRowLeavesTheKeyAndReadsAsNull()
    {
        var key = Guid.NewGuid();
        var order = new AssocOrder();
        order.SpoBeginLoading();
        Property(AssocOrder.SpoMetadata, "Shipper").SetValue!(order, key);
        order.SpoEndLoading();
        var association = Association(AssocOrder.SpoMetadata, "Shipper");

        association.SetValue(order, null);
        Assert.True(association.GetIsLoaded(order));
        Assert.Null(order.Shipper);
        Assert.Equal(key, order.ShipperKey);
    }

    [Fact]
    public void MetadataDelegatesLoadACollection()
    {
        var customer = Loaded();
        var association = Association(AssocCustomer.SpoMetadata, "Orders");
        Assert.Same(customer.Orders, association.GetValue(customer));
        Assert.False(association.GetIsLoaded(customer));

        var first = new AssocOrder();
        var orders = new List<AssocOrder> { first };
        association.SetValue(customer, orders);
        Assert.True(association.GetIsLoaded(customer));
        Assert.True(customer.Orders.IsLoaded);
        Assert.Equal(orders, customer.Orders);
        orders.Clear(); // a copy: the caller's list cannot change the collection
        Assert.Single(customer.Orders);
        Assert.Same(first, customer.Orders[0]);
        Assert.Contains(first, customer.Orders);
        Assert.DoesNotContain(new AssocOrder(), customer.Orders);

        association.SetValue(customer, null);
        Assert.Empty(customer.Orders);

        association.SetIsLoaded(customer, false);
        Assert.Throws<SpoNavigationNotLoadedException>(() => customer.Orders.Count);
    }

    [Fact]
    public void AReadOnlyObjectRefusesAReference()
    {
        var order = new AssocOrder();
        order.SpoMarkReadOnly();
        Assert.Throws<SpoObjectStateException>(() => order.Shipper = new AssocShipper { Id = Guid.NewGuid() });
        Assert.Throws<SpoObjectStateException>(() => order.Shipper = null);
    }

    [Theory]
    [InlineData("de", "nicht geladen")]
    [InlineData("hr", "nije učitana")]
    [InlineData("es", "no se ha cargado")]
    public void TheMessageIsTranslated(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo(culture);
            Assert.Contains(expected, Assert.Throws<SpoNavigationNotLoadedException>(() => Loaded().Orders.Count).Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
