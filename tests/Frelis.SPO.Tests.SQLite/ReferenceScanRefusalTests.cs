using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoEntity("5d0c7a3e-2b61-4c8f-9a14-6e3b8f2d9a01")]
public partial class RsItem : SPOBaseObject
{
    // SQLite stores a decimal as text by default (D-44): it cannot be compared or ordered in SQL.
    [SpoField(1)][SpoPrecision(18, 2)] public decimal Price { get => field; set => SetPropertyValue(nameof(Price), ref field, value); }

    [SpoAssociation("RsLine-Item")] public SpoCollection<RsLine> Lines => GetCollection<RsLine>(nameof(Lines));
}

[SpoEntity("5d0c7a3e-2b61-4c8f-9a14-6e3b8f2d9a02")]
public partial class RsLine : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }

    [SpoField(2), SpoAssociation("RsLine-Item")] public partial RsItem? Item { get; set; }
}

public sealed class RsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [RsItem.SpoMetadata, RsLine.SpoMetadata];
}

/// <summary>An operand that counts its reads: a refused comparison or sort must fail before any later operand is evaluated (CR-24).</summary>
public sealed class ReferenceScanRefusalTests(SqliteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    private sealed class Probe
    {
        public int Reads { get; private set; }
        public decimal Minimum { get { Reads++; return 1m; } }
        public int Number { get { Reads++; return 1; } }
    }

    private ISpoObjectSpace Space() =>
        new SpoModelBuilder().AddModule<RsModule>().UseSchemaMode(SpoSchemaMode.CreateOrCheck).Build(NewProvider()).OpenObjectSpace(Db);

    [Fact]
    public void AnUncomparableReferenceColumnIsRefusedInFindObjectBeforeTheOperandIsRead()
    {
        using var space = Space();
        var probe = new Probe();

        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => space.FindObject<RsLine>(x => x.Item!.Price > probe.Minimum));

        Assert.Equal("SPO1013", refused.Code);
        Assert.Equal(0, probe.Reads);
    }

    [Fact]
    public void AnUncomparableReferenceColumnIsRefusedInAQueryBeforeTheOperandIsRead()
    {
        using var space = Space();
        var probe = new Probe();

        var refused = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<RsLine>().Where(x => x.Item!.Price > probe.Minimum).ToList());

        Assert.Equal("SPO1013", refused.Code);
        Assert.Equal(0, probe.Reads);
    }

    [Fact]
    public void AnUnorderableReferenceSortIsRefusedBeforeALaterOperandIsRead()
    {
        using var space = Space();
        var probe = new Probe();

        var refused = Assert.Throws<SpoQueryNotSupportedException>(() =>
            space.Query<RsLine>().OrderBy(x => x.Item!.Price).Where(x => x.Number == probe.Number).ToList());

        Assert.Equal("SPO1013", refused.Code);
        Assert.Equal(0, probe.Reads);
    }

    [Fact]
    public void AComparableReferenceColumnStillReadsItsOperandOnce()
    {
        using var space = Space();
        var probe = new Probe();

        Assert.Empty(space.Query<RsLine>().Where(x => x.Item!.Id == Guid.Empty && x.Number == probe.Number).ToList());

        Assert.Equal(1, probe.Reads);
    }
}
