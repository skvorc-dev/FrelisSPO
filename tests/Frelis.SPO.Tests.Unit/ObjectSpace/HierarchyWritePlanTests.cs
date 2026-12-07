using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Unit.ObjectSpace;

/// <summary>The tables a save of a hierarchy object touches (card P1.F2b.4, D-84), on the mixed chain of the step's worked example.</summary>
public sealed class HierarchyWritePlanTests
{
    private const int Id = 1000001, Version = 1000006, Number = 1, Total = 2, Reason = 3, Share = 4;

    private static readonly EntityId Document = new(Guid.Parse("00000000-0000-0000-0000-0000000000d1"));
    private static readonly EntityId Invoice = new(Guid.Parse("00000000-0000-0000-0000-0000000000d2"));
    private static readonly EntityId CreditNote = new(Guid.Parse("00000000-0000-0000-0000-0000000000d3"));
    private static readonly EntityId PartialCredit = new(Guid.Parse("00000000-0000-0000-0000-0000000000d4"));

    private static PropertyMetadata P(int number, string name, bool nullable = false) => new(number, name, typeof(string), nullable);

    private static EntityMetadata Make(EntityId id, string name, PropertyMetadata[] properties, HierarchyMetadata? hierarchy) =>
        new(id, "App." + name, properties) { Hierarchy = hierarchy };

    // Document (root) -> Invoice (parent table), Document -> CreditNote (own table) -> PartialCredit (parent table, so the credit note's table).
    private static readonly PropertyMetadata[] Root = [P(Id, "Id"), P(Version, "Version"), P(Number, "Number")];

    private static readonly EntityMetadata[] Entities =
    [
        Make(Document, "Document", Root, null),
        Make(Invoice, "Invoice", [.. Root, P(Total, "Total")], new HierarchyMetadata(Document, Document, SpoInheritance.ParentTable, Document, 3, [Id, Version, Number])),
        Make(CreditNote, "CreditNote", [.. Root, P(Reason, "Reason")], new HierarchyMetadata(Document, Document, SpoInheritance.OwnTable, CreditNote, 3, [Id, Version, Number])),
        Make(PartialCredit, "PartialCredit", [.. Root, P(Reason, "Reason"), P(Share, "Share")],
            new HierarchyMetadata(Document, CreditNote, SpoInheritance.ParentTable, CreditNote, 4, [Id, Version, Number, Reason])),
    ];

    private static readonly SchemaBuilder.TableMap Map = SchemaBuilder.TableMap.Of(Entities);

    private static IReadOnlyList<HierarchyWritePlan.Level> Levels(int concrete) => HierarchyWritePlan.Levels(Entities, concrete, Map);

    [Fact]
    public void AnInsertWritesTheRootRowFirstThenTheOwnTableWithTheParentTableClassesFieldsInIt()
    {
        var levels = Levels(3);

        Assert.Equal(2, levels.Count);
        Assert.True(levels[0].IsRoot);
        Assert.Equal([Number, Id, Version], levels[0].FieldNumbers.Order());
        Assert.Equal(Map.Own[2], levels[1].Table);
        Assert.Equal([Id, Reason, Share], levels[1].FieldNumbers); // the credit note's own key and fields, then the partial credit's share
        Assert.Equal(Map.Own[2], Map.Own[3]);
    }

    [Fact]
    public void AParentTableClassHasOnlyTheRootLevel()
    {
        var levels = Levels(1);

        var level = Assert.Single(levels);
        Assert.Equal([Number, Total, Id, Version], level.FieldNumbers.Order());
    }

    [Fact]
    public void AnUpdateOfOnlyAnOwnTableColumnStillWritesTheRootRowFirst()
    {
        var update = HierarchyWritePlan.ForUpdate(Levels(3), new HashSet<int> { Share });

        Assert.Equal([Map.Own[0], Map.Own[2]], update.Select(l => l.Table));
    }

    [Fact]
    public void AnUpdateOfARootColumnLeavesTheOwnTableAlone()
    {
        var update = HierarchyWritePlan.ForUpdate(Levels(3), new HashSet<int> { Number });

        Assert.Equal([Map.Own[0]], update.Select(l => l.Table));
    }

    [Fact]
    public void AHardDeleteRemovesTheOwnTableRowBeforeTheRootRow()
    {
        var delete = HierarchyWritePlan.ForDelete(Levels(3));

        Assert.Equal([Map.Own[2], Map.Own[0]], delete.Select(l => l.Table));
    }

    [Fact]
    public void RequiredPropertiesOfParentTableClassesAreCheckedBecauseTheirColumnsAreNullable()
    {
        Assert.Equal(["Share"], HierarchyWritePlan.RequiredInNullableColumns(Entities, 3).Select(p => p.ClrName)); // the credit note's reason has a table of its own
        Assert.Equal(["Total"], HierarchyWritePlan.RequiredInNullableColumns(Entities, 1).Select(p => p.ClrName));
        Assert.Empty(HierarchyWritePlan.RequiredInNullableColumns(Entities, 0));
        Assert.Empty(HierarchyWritePlan.RequiredInNullableColumns(Entities, 2));
    }
}
