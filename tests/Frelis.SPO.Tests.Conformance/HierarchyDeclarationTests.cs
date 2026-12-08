using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f601"), SpoTypeName("Business document")]
public abstract partial class HdDocument : SPOBaseObject
{
    [SpoField(1), SpoMaxLength(40)] public string Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); } = "";
}

[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f602"), SpoMapInheritance(SpoInheritance.OwnTable), SpoTypeName("Credit note")]
public partial class HdCreditNote : HdDocument
{
    [SpoField(3), SpoMaxLength(40)] public string Reason { get => field; set => SetPropertyValue(nameof(Reason), ref field, value); } = "";
}

[SpoEntity("4a7b8c10-2d3e-4f50-8a61-b2c3d4e5f603"), SpoMapInheritance(SpoInheritance.ParentTable)]
public sealed partial class HdPartialCredit : HdCreditNote
{
    [SpoField(4)] public int Share { get => field; set => SetPropertyValue(nameof(Share), ref field, value); }
}

public sealed class HierarchyDeclarationModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [HdDocument.SpoMetadata, HdCreditNote.SpoMetadata, HdPartialCredit.SpoMetadata];
}

/// <summary>A declared hierarchy (card P1.F2b.1, D-84): its metadata is complete.</summary>
public abstract class HierarchyDeclarationTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    [ConformanceFact]
    public void TheGeneratedMetadataDescribesTheHierarchy()
    {
        Assert.Null(HdDocument.SpoMetadata.Hierarchy);
        Assert.Equal("Business document", HdDocument.SpoMetadata.TypeName);
        Assert.Null(HdCreditNote.SpoMetadata.TypeName); // a derived class carries its name in the hierarchy
        var note = HdCreditNote.SpoMetadata.Hierarchy!;
        Assert.Equal(SpoInheritance.OwnTable, note.Mode);
        Assert.Equal(HdDocument.SpoMetadata.Id, note.RootId);
        Assert.Equal(HdDocument.SpoMetadata.Id, note.ParentId);
        Assert.Equal(HdCreditNote.SpoMetadata.Id, note.TableId);
        Assert.Equal("Credit note", note.TypeName);
        Assert.Equal(13, note.ParentSlotEnd);

        var leaf = HdPartialCredit.SpoMetadata.Hierarchy!;
        Assert.Equal(SpoInheritance.ParentTable, leaf.Mode);
        Assert.Equal(HdDocument.SpoMetadata.Id, leaf.RootId);
        Assert.Equal(HdCreditNote.SpoMetadata.Id, leaf.ParentId);
        Assert.Equal(HdCreditNote.SpoMetadata.Id, leaf.TableId); // the nearest ancestor that has a table
        Assert.Equal(14, leaf.ParentSlotEnd);
        Assert.Contains(1, leaf.ParentFieldNumbers);
        Assert.Contains(3, leaf.ParentFieldNumbers);
        Assert.DoesNotContain(4, leaf.ParentFieldNumbers);
        Assert.Equal(["Number", "Reason", "Share"], HdPartialCredit.SpoMetadata.Properties.Where(p => p.Number < 1000).Select(p => p.ClrName).Order(StringComparer.Ordinal));
    }
}
