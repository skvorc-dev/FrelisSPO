using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance.Security;

// A hostile explicit column name is an activation error (SPO1003), the same as a hostile conventional name (S-26).
// The generator writes any [SpoColumn] string as a literal, so the activation check is the only gate.
[SpoEntity("9d4e6f10-2c7b-4a85-8e31-6b0f5d2a7c42")]
public partial class HostileColumnRecord : SPOBaseObject
{
    [SpoField(1)][SpoColumn("x\"; DROP TABLE y; --")] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class HostileColumnModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HostileColumnRecord.SpoMetadata];
}

public abstract class ColumnNameInjectionTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly EntityId Entity = new(new Guid("b7e2c4a9-1d3f-4a6e-9c8b-5f0e2d7a1b37"));

    private void ActivateWithColumnName(string columnName)
    {
        HostileMetadataModule.Use(new EntityMetadata(Entity, "Customer", [new PropertyMetadata(1, "Name", typeof(string), false, columnName: columnName)]));
        new SpoModelBuilder().AddModule<HostileMetadataModule>().Build(NewProvider());
    }

    [ConformanceTheory]
    [MemberData(nameof(IdentifierInjectionTests.HostileNames), MemberType = typeof(IdentifierInjectionTests))]
    public void HostileExplicitColumnNameIsRejectedAtActivation(string name)
    {
        if (IsLegalLength(name))
            return; // a limit above this length makes the name legal; the longer case is rejected
        var ex = Assert.Throws<SpoModelException>(() => ActivateWithColumnName(name));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceTheory]
    [MemberData(nameof(IdentifierInjectionTests.BlankNames), MemberType = typeof(IdentifierInjectionTests))]
    public void BlankExplicitColumnNameIsRejectedAtActivation(string name)
    {
        var ex = Assert.Throws<SpoModelException>(() => ActivateWithColumnName(name));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceFact]
    public void GeneratedHostileColumnNameIsRejectedAtActivationNotAtCompilation()
    {
        var ex = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<HostileColumnModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.InvalidName, ex.Code);
    }

    [ConformanceFact]
    public void ExplicitNameAtTheLengthLimitIsAccepted()
    {
        var exception = Record.Exception(() => ActivateWithColumnName(new string('b', NewProvider().MaxIdentifierLength)));
        Assert.Null(exception);
    }
}
