using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>Card P1.F26.2: the middle-tier model fingerprint over generated metadata, once per activated model.</summary>
public sealed class ModelFingerprintSqliteTests
{
    [Fact]
    public void FingerprintIsComputedOncePerModelAndEqualForTheSameMetadata()
    {
        var first = new SpoModelBuilder().AddModule<AggregatedModule>().Build(new SqliteProvider());
        var second = new SpoModelBuilder().AddModule<AggregatedModule>().Build(new SqliteProvider());

        var fingerprint = SpoModelFingerprint.Of(first);

        Assert.Same(fingerprint, SpoModelFingerprint.Of(first));
        Assert.Equal(SpoModelFingerprint.Compute(first.Entities), fingerprint);
        Assert.Equal(fingerprint, SpoModelFingerprint.Of(second));
    }

    [Fact]
    public void ModelsWithOtherEntitiesHaveOtherFingerprints()
    {
        var aggregated = new SpoModelBuilder().AddModule<AggregatedModule>().Build(new SqliteProvider());
        var saveHooks = new SpoModelBuilder().AddModule<SaveHookModule>().Build(new SqliteProvider());

        Assert.NotEqual(SpoModelFingerprint.Of(aggregated), SpoModelFingerprint.Of(saveHooks));
    }

    // Card P1.F26.7: the server fingerprints its definition; a model built from the same modules has the same fingerprint.
    [Fact]
    public void DefinitionAndModelOfTheSameModulesHaveTheSameFingerprint()
    {
        var builder = new SpoModelBuilder().AddModule<AggregatedModule>();
        var definition = builder.Define();

        Assert.Same(SpoModelFingerprint.Of(definition), SpoModelFingerprint.Of(definition));
        Assert.Equal(SpoModelFingerprint.Of(builder.Build(new SqliteProvider())), SpoModelFingerprint.Of(definition));
    }
}
