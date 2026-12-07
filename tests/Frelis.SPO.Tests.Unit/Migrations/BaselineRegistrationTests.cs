using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Migrations;

public sealed class BaselineRegistrationTests
{
    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public ISpoConnection Open(string connectionString) => throw new NotSupportedException();
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
    }

    private static string Snapshot => new SpoModelBuilder().Build(new StubProvider()).ExportSchemaSnapshot();

    private static SpoModelException Fails(params SpoBaselineRegistration[] baselines)
    {
        var builder = new SpoModelBuilder();
        foreach (var baseline in baselines)
            builder.UseBaseline(baseline);
        return Assert.Throws<SpoModelException>(() => builder.Build(new StubProvider()));
    }

    private static SpoAdoptionSource Source(string table = "legacy") => new("interim", table, _ => "1", ["1"]);

    [Fact]
    public void AValidBaselineBuilds()
    {
        new SpoModelBuilder().UseBaseline(new("app", 10, "B", Snapshot, Source())).Build(new StubProvider());
    }

    [Fact]
    public void ABaselineOfAnUnknownStreamFailsActivation()
    {
        Assert.Equal("SPO1045", Fails(new SpoBaselineRegistration("crm", 1, "B", Snapshot)).Code);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public void ABaselineWithAnUnreadableSnapshotFailsActivation(string snapshot)
    {
        Assert.Equal("SPO1061", Fails(new SpoBaselineRegistration("app", 1, "B", snapshot)).Code);
    }

    [Fact]
    public void TwoBaselinesForOneStreamFailActivation()
    {
        Assert.Equal("SPO1061", Fails(new SpoBaselineRegistration("app", 1, "A", Snapshot), new SpoBaselineRegistration("app", 2, "B", Snapshot)).Code);
    }

    [Theory]
    [InlineData("bad name")]
    [InlineData("x\";drop table y;--")]
    public void AForeignTableThatIsNotAnIdentifierFailsActivation(string table)
    {
        Assert.Equal("SPO1061", Fails(new SpoBaselineRegistration("app", 1, "B", Snapshot, Source(table))).Code);
    }

    [Fact]
    public void ExportingAnUnknownStreamIsRefused()
    {
        var model = new SpoModelBuilder().Build(new StubProvider());
        Assert.Throws<ArgumentException>(() => model.ExportSchemaSnapshot("crm"));
        Assert.Contains("\"app\"", model.ExportSchemaSnapshot());
    }

    [Fact]
    public void ASourceNeedsAtLeastOneBaselineVersion()
    {
        Assert.Throws<ArgumentException>(() => new SpoAdoptionSource("n", "t", _ => "1", []));
    }
}
