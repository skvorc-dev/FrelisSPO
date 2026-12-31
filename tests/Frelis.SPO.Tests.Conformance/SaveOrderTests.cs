using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("f8ff1c5f-cb73-4fb8-91a2-02cec7e000c2")]
public partial class OrdParent : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

[SpoEntity("7ea873e3-23e8-4732-b234-f3a2804493f7")]
public partial class OrdChild : SPOLiteObject<Guid>
{
    [SpoField(2)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(1), SpoAssociation("OrdChild-Parent")] public partial OrdParent Parent { get; set; }

    [SpoKeyOf(nameof(Parent))] public partial Guid ParentId { get; }
}

[SpoEntity("d11c48fd-a6f5-44bc-8117-21c1a1d794b7")]
public partial class OrdGrandChild : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("OrdGrandChild-Child")] public partial OrdChild Child { get; set; }

    [SpoKeyOf(nameof(Child))] public partial Guid ChildId { get; }
}

[SpoEntity("33df587f-54ed-42b9-9b4a-965b6ec77395")]
public partial class OrdNode : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("OrdNode-Parent")] public partial OrdNode? Parent { get; set; }

    [SpoKeyOf(nameof(Parent))] public partial Guid? ParentId { get; }
}

[SpoEntity("287e7d78-068a-448e-8a22-4758a0908aa2")]
public partial class OrdPassport : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("OrdPassport-Owner", Unique = true)] public partial OrdParent Owner { get; set; }

    [SpoKeyOf(nameof(Owner))] public partial Guid OwnerId { get; }
}

[SpoEntity("5c787f22-1a2b-4a05-91ba-9e7cbeda77f4")]
public partial class CycleA : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("CycleA-B")] public partial CycleB B { get; set; }

    [SpoKeyOf(nameof(B))] public partial Guid BId { get; }
}

[SpoEntity("31a92d13-4d3e-4afe-8bfe-869503dd94c4")]
public partial class CycleB : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("CycleB-A")] public partial CycleA A { get; set; }

    [SpoKeyOf(nameof(A))] public partial Guid AId { get; }
}

[SpoEntity("c220758f-4cf4-479f-a48e-d9b4c5d52017")]
public partial class LoopA : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("LoopA-B")] public partial LoopB? B { get; set; }

    [SpoKeyOf(nameof(B))] public partial Guid? BId { get; }
}

[SpoEntity("bfda1377-3fe6-42a9-a800-34aadca914de")]
public partial class LoopB : SPOLiteObject<Guid>
{
    [SpoField(1), SpoAssociation("LoopB-A")] public partial LoopA A { get; set; }

    [SpoKeyOf(nameof(A))] public partial Guid AId { get; }
}

public sealed class OrderModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities =>
        [OrdParent.SpoMetadata, OrdChild.SpoMetadata, OrdGrandChild.SpoMetadata, OrdNode.SpoMetadata, OrdPassport.SpoMetadata];
}

public sealed class PairModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [OrdParent.SpoMetadata, OrdChild.SpoMetadata];
}

public sealed class RequiredCycleModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [CycleA.SpoMetadata, CycleB.SpoMetadata];
}

public sealed class NullableLoopModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [LoopA.SpoMetadata, LoopB.SpoMetadata];
}

/// <summary>Save order and foreign-key constraints of associations (D-63, A-08).</summary>
public abstract class SaveOrderTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private ISpoObjectSpace Open<TModule>(SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck) where TModule : ISpoModule, new() =>
        new SpoModelBuilder().AddModule<TModule>().UseSchemaMode(mode).Build(NewProvider()).OpenObjectSpace(Db);

    private long Count(string table) => Convert.ToInt64(Db.Scalar($"SELECT count(*) FROM \"{table}\""));

    [ConformanceFact]
    public void ParentAndChildrenAddedInAnyOrderAreSavedInOneCall()
    {
        // Added in the reverse of the dependency order: the grandchild first, its ancestors last.
        OrdGrandChild grandChild;
        OrdChild child;
        OrdParent parent;
        using (var space = Open<OrderModule>())
        {
            grandChild = space.CreateObject<OrdGrandChild>();
            child = space.CreateObject<OrdChild>();
            child.Name = "c";
            parent = space.CreateObject<OrdParent>();
            parent.Name = "p";
            child.Parent = parent;
            grandChild.Child = child;
            space.CommitChanges();
        }

        Assert.Equal((1L, 1L, 1L), (Count("OrdParent"), Count("OrdChild"), Count("OrdGrandChild")));
        using var check = Open<OrderModule>();
        Assert.Equal(parent.Id, check.GetObjectByKey<OrdChild>(child.Id)!.ParentId);
        Assert.Equal(child.Id, check.GetObjectByKey<OrdGrandChild>(grandChild.Id)!.ChildId);
    }

    [ConformanceFact]
    public void ARowThatRefersToItsOwnTableIsSavedAfterTheRowItRefersTo()
    {
        OrdNode root;
        OrdNode leaf;
        using (var space = Open<OrderModule>())
        {
            leaf = space.CreateObject<OrdNode>(); // added before the node it will refer to
            root = space.CreateObject<OrdNode>();
            leaf.Parent = root;
            space.CommitChanges();
        }

        using var check = Open<OrderModule>();
        Assert.Equal(root.Id, check.GetObjectByKey<OrdNode>(leaf.Id)!.ParentId);
    }

    [ConformanceFact]
    public void DeletingParentAndChildrenInOneSaveDeletesTheChildrenFirst()
    {
        OrdParent parent;
        OrdChild child;
        using (var space = Open<OrderModule>())
        {
            parent = space.CreateObject<OrdParent>();
            parent.Name = "p";
            child = space.CreateObject<OrdChild>();
            child.Name = "c";
            child.Parent = parent;
            space.CommitChanges();
        }

        using (var space = Open<OrderModule>())
        {
            space.Delete(space.GetObjectByKey<OrdParent>(parent.Id)!); // the parent first, though its row must go last
            space.Delete(space.GetObjectByKey<OrdChild>(child.Id)!);
            space.CommitChanges();
        }

        Assert.Equal((0L, 0L), (Count("OrdParent"), Count("OrdChild")));
    }

    [ConformanceFact]
    public void MovingAChildOffAParentAndDeletingTheParentWorksInOneSave()
    {
        OrdParent oldParent;
        OrdParent newParent;
        OrdChild child;
        using (var space = Open<OrderModule>())
        {
            oldParent = space.CreateObject<OrdParent>();
            oldParent.Name = "old";
            newParent = space.CreateObject<OrdParent>();
            newParent.Name = "new";
            child = space.CreateObject<OrdChild>();
            child.Name = "c";
            child.Parent = oldParent;
            space.CommitChanges();
        }

        using (var space = Open<OrderModule>())
        {
            space.Delete(space.GetObjectByKey<OrdParent>(oldParent.Id)!);
            space.GetObjectByKey<OrdChild>(child.Id)!.Parent = newParent;
            space.CommitChanges();
        }

        using var check = Open<OrderModule>();
        Assert.Null(check.GetObjectByKey<OrdParent>(oldParent.Id));
        Assert.Equal(newParent.Id, check.GetObjectByKey<OrdChild>(child.Id)!.ParentId);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReparentingIntoANewCycleAndDeletingTheOldParentWorksInOneSave(bool async)
    {
        Guid oldParentId;
        Guid childId;
        using (var seed = Open<OrderModule>())
        {
            var oldParent = seed.CreateObject<OrdNode>();
            var child = seed.CreateObject<OrdNode>();
            child.Parent = oldParent;
            seed.CommitChanges();
            (oldParentId, childId) = (oldParent.Id, child.Id);
        }

        await using var space = Open<OrderModule>();
        var replaced = Assert.IsType<OrdNode>(space.GetObjectByKey<OrdNode>(oldParentId));
        var existing = Assert.IsType<OrdNode>(space.GetObjectByKey<OrdNode>(childId));
        space.Delete(replaced);
        var first = space.CreateObject<OrdNode>();
        var second = space.CreateObject<OrdNode>();
        var self = space.CreateObject<OrdNode>();
        (first.Parent, second.Parent, self.Parent, existing.Parent) = (second, first, self, first);

        var result = async ? await space.CommitChangesAsync() : space.CommitChanges();

        Assert.Equal(3, result.Inserted.Count);
        Assert.Contains(first, result.Inserted);
        Assert.Contains(second, result.Inserted);
        Assert.Contains(self, result.Inserted);
        Assert.Same(existing, Assert.Single(result.Updated));
        Assert.Same(replaced, Assert.Single(result.Deleted));
        Assert.False(space.IsModified);

        using var fresh = Open<OrderModule>();
        Assert.Null(fresh.GetObjectByKey<OrdNode>(oldParentId));
        Assert.Equal(first.Id, Assert.IsType<OrdNode>(fresh.GetObjectByKey<OrdNode>(childId)).ParentId);
        Assert.Equal(second.Id, Assert.IsType<OrdNode>(fresh.GetObjectByKey<OrdNode>(first.Id)).ParentId);
        Assert.Equal(first.Id, Assert.IsType<OrdNode>(fresh.GetObjectByKey<OrdNode>(second.Id)).ParentId);
        Assert.Equal(self.Id, Assert.IsType<OrdNode>(fresh.GetObjectByKey<OrdNode>(self.Id)).ParentId);
        Assert.Equal(4L, Count("OrdNode"));
    }

    [ConformanceFact]
    public void DeletingAParentThatHasChildrenFailsAndLeavesTheTrackingStateAsItWas()
    {
        OrdParent parent;
        OrdChild child;
        using var space = Open<OrderModule>();
        parent = space.CreateObject<OrdParent>();
        parent.Name = "p";
        child = space.CreateObject<OrdChild>();
        child.Name = "c";
        child.Parent = parent;
        space.CommitChanges();

        space.Delete(parent);
        // The child is tracked and keeps its row: the guard in front of a real delete (D-83) refuses the commit before a statement runs.
        var ex = Assert.Throws<SpoReferencedObjectException>(() => space.CommitChanges());
        Assert.Equal("SPO1110", ex.Code);
        Assert.Equal([child.Id], Assert.Single(ex.Referrers).Keys.Select(k => k.ValueAt(0)));
        Assert.Equal((1L, 1L), (Count("OrdParent"), Count("OrdChild")));

        // The delete is still pending: deleting the child as well now lets the same save through, children first.
        Assert.Null(space.GetObjectByKey<OrdParent>(parent.Id));
        space.Delete(child);
        space.CommitChanges();
        Assert.Equal((0L, 0L), (Count("OrdParent"), Count("OrdChild")));
    }

    [ConformanceFact]
    public void ARowReferringToAMissingParentIsRejectedByTheDatabase()
    {
        using var space = Open<OrderModule>();
        var ordChild = space.CreateObject<OrdChild>();
        ReferenceKey.Set(ordChild, "Parent", Guid.NewGuid());
        ordChild.Name = "orphan";
        Assert.Throws<SpoForeignKeyViolationException>(() => space.CommitChanges());
        Assert.Equal(0L, Count("OrdChild"));
    }

    [ConformanceFact]
    public void ASecondDependentOfAOneToOneReferenceFailsWithAUniqueViolation()
    {
        OrdParent parent;
        using var space = Open<OrderModule>();
        parent = space.CreateObject<OrdParent>();
        parent.Name = "p";
        space.CreateObject<OrdPassport>().Owner = parent;
        space.CommitChanges();

        space.CreateObject<OrdPassport>().Owner = parent;
        Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        Assert.Equal(1L, Count("OrdPassport"));
    }

    [ConformanceFact]
    public void ARolledBackSaveWritesNothingAndKeepsEverythingPending()
    {
        OrdParent parent;
        OrdChild child;
        OrdPassport first;
        OrdPassport second;
        using var space = Open<OrderModule>();
        second = space.CreateObject<OrdPassport>();
        child = space.CreateObject<OrdChild>();
        child.Name = "c";
        first = space.CreateObject<OrdPassport>();
        parent = space.CreateObject<OrdParent>();
        parent.Name = "p";
        child.Parent = first.Owner = second.Owner = parent;
        Assert.Throws<SpoUniqueViolationException>(() => space.CommitChanges());
        Assert.Equal((0L, 0L, 0L), (Count("OrdParent"), Count("OrdChild"), Count("OrdPassport")));

        // Everything is still pending: removing the offending row lets the rest through in the same space.
        space.Delete(second);
        space.CommitChanges();
        Assert.Equal((1L, 1L, 1L), (Count("OrdParent"), Count("OrdChild"), Count("OrdPassport")));
    }

    private sealed class IndexOnly : Frelis.SPO.Abstractions.Migrations.SpoMigration
    {
        protected override void Up(Frelis.SPO.Abstractions.Migrations.SpoMigrationBuilder m) => m.CreateIndex("OrdChild", "ix_OrdChild_Parent", ["Parent"]);
    }

    [ConformanceFact]
    public void CheckOnlyNeitherRequiresNorChecksForeignKeys()
    {
        Db.Execute(Db.Ddl("CREATE TABLE \"OrdParent\" (\"Id\" BLOB NOT NULL, \"Name\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))"));
        Db.Execute(Db.Ddl("CREATE TABLE \"OrdChild\" (\"Id\" BLOB NOT NULL, \"Parent\" BLOB NOT NULL, \"Name\" TEXT NOT NULL, PRIMARY KEY (\"Id\"))"));

        // The index of the reference column is part of the model and required (P1.F8.2a); the foreign key is not.
        Db.ApplyOperations(new IndexOnly().GetOperations());

        using var space = Open<PairModule>(SpoSchemaMode.CheckOnly);
        var ordChild = space.CreateObject<OrdChild>();
        ReferenceKey.Set(ordChild, "Parent", Guid.NewGuid());
        ordChild.Name = "no constraint, so no violation";
        space.CommitChanges();
        Assert.Equal(1L, Count("OrdChild"));
    }

    [ConformanceFact]
    public void ACycleOfRequiredReferencesFailsActivationWithSpo1038()
    {
        var ex = Assert.Throws<SpoModelException>(() =>
            new SpoModelBuilder().AddModule<RequiredCycleModule>().Build(NewProvider()));
        Assert.Equal("SPO1038", ex.Code);
        Assert.Equal(SpoModelException.RequiredReferenceCycle, ex.Code);
        Assert.Contains("CycleA", ex.Message);
        Assert.Contains("CycleB", ex.Message);
    }

    [ConformanceFact]
    public void ACycleThroughANullableForeignKeyIsAllowedAndSavesTheNullableRowFirst()
    {
        LoopA a;
        LoopB b;
        using (var space = Open<NullableLoopModule>())
        {
            b = space.CreateObject<LoopB>();
            a = space.CreateObject<LoopA>();
            b.A = a; // a.BId stays null for now
            space.CommitChanges();

            a.B = b;
            space.CommitChanges();
        }

        using var check = Open<NullableLoopModule>();
        Assert.Equal(b.Id, check.GetObjectByKey<LoopA>(a.Id)!.BId);
        Assert.Equal(a.Id, check.GetObjectByKey<LoopB>(b.Id)!.AId);
    }
}
