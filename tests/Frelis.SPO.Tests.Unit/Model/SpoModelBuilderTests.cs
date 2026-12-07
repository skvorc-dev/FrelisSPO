using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

public sealed class SpoModelBuilderTests
{
    private static readonly Guid CustomerId = new("0195f0a2-0000-7000-8000-000000000001");
    private static readonly Guid OrderId = new("0195f0a2-0000-7000-8000-000000000002");

    // A capability stub, not a database mock: Core only reads the declared set.
    private sealed class StubProvider(params SpoCapability[] capabilities) : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(capabilities);
        public int MaxIdentifierLength { get; init; } = 63;
        public int MaxParameters { get; init; } = 32766;
    }

    private sealed class CustomerModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [new EntityMetadata(new EntityId(CustomerId), "App.Customer", [new PropertyMetadata(1, "Name", typeof(string), false)])];
    }

    private sealed class OrderModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [new EntityMetadata(new EntityId(OrderId), "App.Order", [new PropertyMetadata(1, "Total", typeof(decimal), false)])];
    }

    // Contributes the same entity ID as CustomerModule under another name: a conflict across modules.
    private sealed class LegacyCustomerModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [new EntityMetadata(new EntityId(CustomerId), "Legacy.Customer", [new PropertyMetadata(1, "Name", typeof(string), false)])];
    }

    private static readonly StubProvider Atomic = new(SpoCapability.AtomicSaveChanges);

    [Fact]
    public void ProviderIdentifierLimitAppliesToConvertedNames()
    {
        // "App.Customer" -> "Customer" is 8 characters, "Name" 4: a limit of 7 rejects the table name at activation (D-60).
        var ex = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<CustomerModule>().Build(new StubProvider(SpoCapability.AtomicSaveChanges) { MaxIdentifierLength = 7 }));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [Fact]
    public void TableWithMoreColumnsThanParametersFailsActivation()
    {
        // The Customer table has one column, so a provider that accepts no parameters cannot insert a row.
        var ex = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<CustomerModule>().Build(new StubProvider(SpoCapability.AtomicSaveChanges) { MaxParameters = 0 }));
        Assert.Equal("SPO1024", ex.Code);
        Assert.Equal(SpoModelException.TooManyColumns, ex.Code);
    }

    [Fact]
    public void TwoModulesActivateInRegistrationOrder()
    {
        var model = new SpoModelBuilder().AddModule<CustomerModule>().AddModule<OrderModule>().Build(Atomic);
        Assert.Equal(["App.Customer", "App.Order"], model.Entities.Select(entity => entity.ClrName));
    }

    [Fact]
    public void ModuleAddedTwiceIsRegisteredOnce()
    {
        var model = new SpoModelBuilder().AddModule<CustomerModule>().AddModule<CustomerModule>().Build(Atomic);
        Assert.Single(model.Entities);
    }

    [Fact]
    public void DuplicateEntityAcrossModulesFailsWithSpo1002()
    {
        var builder = new SpoModelBuilder().AddModule<CustomerModule>().AddModule<LegacyCustomerModule>();
        var ex = Assert.Throws<SpoModelException>(() => builder.Build(Atomic));
        Assert.Equal("SPO1002", ex.Code);
    }

    [Fact]
    public void MissingRequiredCapabilityFailsWithSpo1001()
    {
        var builder = new SpoModelBuilder().AddModule<CustomerModule>();
        var ex = Assert.Throws<SpoCapabilityMissingException>(() => builder.Build(new StubProvider()));
        Assert.Equal("SPO1001", ex.Code);
        Assert.Equal(SpoCapability.AtomicSaveChanges, ex.Capability);
    }

    [Fact]
    public void NullProviderIsRejected() =>
        Assert.Throws<ArgumentNullException>(() => new SpoModelBuilder().Build(null!));
}
