using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class AliasValueTests(SqliteFixture fixture) : Conformance.AliasValueTests(fixture), IClassFixture<SqliteFixture>;

public sealed class WiderScalarAliasTests(SqliteFixture fixture) : Conformance.WiderScalarAliasTests(fixture), IClassFixture<SqliteFixture>
{
    [Fact]
    public void ModelRejectsWiderScalarAliasesWhenTheProviderHasNoTranslation()
    {
        var builder = new SpoModelBuilder().AddModule<Conformance.WiderScalarAliasModule>();

        var error = Assert.Throws<SpoModelException>(() => builder.Build(new ProviderWithoutWiderAliases()));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains(nameof(Conformance.WiderAliasEntry), error.Message, StringComparison.Ordinal);
    }

    private sealed class ProviderWithoutWiderAliases : ISpoProvider
    {
        public string Name => "NoScalarAliases";
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
    }
}

public sealed class ChildAliasTests(SqliteFixture fixture) : Conformance.ChildAliasTests(fixture), IClassFixture<SqliteFixture>
{
    [Fact]
    public void ModelRefusesAChildSumOverSqliteTextDecimal()
    {
        var builder = new SpoModelBuilder().AddModule<Conformance.ChildAliasModule>();

        var error = Assert.Throws<SpoModelException>(() => builder.Build(new Frelis.SPO.Provider.SQLite.SqliteProvider()));

        Assert.Equal(SpoModelException.ProviderSettingInvalid, error.Code);
        Assert.Contains(nameof(Conformance.ChildAliasParent.Total), error.Message, StringComparison.Ordinal);
    }
}
