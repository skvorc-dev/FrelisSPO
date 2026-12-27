using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

[SpoEntity("f0a3c1de-5b0e-4c55-9a51-6d1c7e2b9a40")]
public partial class SharedEmptyNote : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
}

public sealed class SharedEmptyModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [SharedEmptyNote.SpoMetadata];
}

/// <summary>
/// ObjectSpaces that hold no new object read one empty list that the whole process shares. A commit that changes it, even by clearing the
/// empty list, makes a commit on another thread fail with "Collection was modified".
/// </summary>
public sealed class SharedEmptyStateTests
{
    [Fact]
    public async Task CommitsWithoutNewObjectsLeaveTheSharedEmptyListsUnchanged()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spo-shared-{Guid.CreateVersion7():N}.db");
        try
        {
            var definition = new SpoModelBuilder().AddModule<SharedEmptyModule>().Define();
            using var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite($"Data Source={path};Pooling=False")));
            Guid id;
            using (var seed = factory.CreateObjectSpace())
            {
                id = seed.CreateObject<SharedEmptyNote>().Id;
                seed.CommitChanges();
            }

            // Another ObjectSpace is in the middle of its own commit while each of these runs.
            var another = SpoObjectSpace.WatchSharedEmpties();
            using (var space = factory.CreateObjectSpace())
            {
                space.CommitChanges();
                space.Query<SharedEmptyNote>().Single(note => note.Id == id).Number = 1;
                space.CommitChanges();
                another();

                another = SpoObjectSpace.WatchSharedEmpties();
                using (var child = space.CreateNestedObjectSpace())
                {
                    child.Query<SharedEmptyNote>().Single(note => note.Id == id).Number = 2;
                    await child.CommitChangesAsync();
                }
                await space.CommitChangesAsync();
                another();

                another = SpoObjectSpace.WatchSharedEmpties();
                space.Delete(space.Query<SharedEmptyNote>().Single(note => note.Id == id));
                space.CommitChanges();
            }
            another();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ANonPersistentCommitLeavesTheSharedEmptyListsUnchanged()
    {
        var definition = new SpoModelBuilder().AddModule<SharedEmptyModule>().Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, o => o.UseSqlite("Data Source=:memory:")));
        using var root = factory.CreateObjectSpace();
        using var space = root.CreateNonPersistentObjectSpace();
        var another = SpoObjectSpace.WatchSharedEmpties();
        space.CommitChanges();
        another();
    }
}
