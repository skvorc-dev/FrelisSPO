using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Abstractions.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

public sealed class ViewActivationTests
{
    private static readonly StubProvider Provider = new();
    private const string ViewId = "ca26a252-0000-4000-8000-000000000001";
    private const string EntityIdText = "ca26a252-0000-4000-8000-000000000002";

    [Theory]
    [InlineData("v_invoice_report", null, null)]
    [InlineData("crm_invoice_report", null, "crm_")]
    [InlineData("custom", "custom", "ignored_")]
    [InlineData("V_INVOICE_REPORT", null, null)]
    public void ResolvedViewNameCannotCollideWithATable(string table, string? name, string? prefix)
    {
        var error = Assert.Throws<SpoModelException>(() => Activate(new Module(table, name, prefix)));
        Assert.Contains("app_" + table, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SpoModelException.DuplicateTableName, error.Code);
    }

    [Theory]
    [InlineData("bad name", null)]
    [InlineData(null, "bad-")]
    [InlineData("this_identifier_is_far_too_long_for_the_provider", null)]
    public void InvalidViewNameFailsActivation(string? name, string? prefix)
    {
        var error = Assert.Throws<SpoModelException>(() => Activate(new Module("invoices", name, prefix)));
        Assert.Equal(SpoModelException.InvalidName, error.Code);
    }

    [Fact]
    public void ViewAndEntityShareTheActivationIdSpace()
    {
        var module = new Module("invoices", null, null, ViewId);
        var error = Assert.Throws<SpoModelException>(() => Activate(module));
        Assert.Equal(SpoModelException.DuplicateEntityId, error.Code);
    }

    [Fact]
    public void AProviderThatRendersNoSqlCannotHaveViews()
    {
        // Card P1.F19.2: the definition is translated at activation, which needs the provider's dialect: refused, never skipped.
        var error = Assert.Throws<SpoModelException>(() => Activate(new Module("invoices", null, null)));
        Assert.Equal(SpoModelException.ViewProviderCannotRender, error.Code);
        Assert.Contains("App.InvoiceReport", error.Message, StringComparison.Ordinal);
    }

    private static SpoModel Activate(Module module)
    {
        var settings = new SpoModelBuilder().UseTablePrefix("app_").UseNamingConvention(SpoNamingConvention.SnakeCase).Define().Options;
        return new SpoModelDefinition([module], [], [], [], settings, new SpoStorageFormats(), new SpoBaseObjectOptions(),
            includesApplicationStream: true).Bind(Provider);
    }

    private sealed class Module(string table, string? name, string? prefix, string entityId = EntityIdText) : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [new EntityMetadata(new EntityId(Guid.Parse(entityId)), "App.Invoice", [new PropertyMetadata(1000001, "Id", typeof(Guid), false)], tableName: table)];

        // Hand-built metadata simulates modules compiled independently, without a shared generator invocation.
        public IEnumerable<ViewMetadata> Views =>
            [new ViewMetadata(new EntityId(Guid.Parse(ViewId)), "App.InvoiceReport", [("Id", typeof(Guid), false)],
                _ => throw new InvalidOperationException(), _ => new Row(), name, prefix)];
    }

    private sealed class Row : SPOBaseView;

    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new InvalidOperationException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 32;
        public int MaxParameters => 100;
    }
}
