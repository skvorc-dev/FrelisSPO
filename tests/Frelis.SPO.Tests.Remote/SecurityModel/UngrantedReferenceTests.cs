using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Security;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.Remote;

/// <summary>
/// A reference, an include or a collection of a class the user has no read grant for loads nothing, locally and through the middle tier alike
/// (site/security-seams.md), while a direct read of that class is refused.
/// </summary>
public abstract class UngrantedReferenceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly ProviderFixture fixture = fixture;

    private static readonly SmCategoryRow Category = new(Guid.CreateVersion7(), 0, "n", 1);
    private static readonly SmFolderRow Folder = new(Guid.CreateVersion7(), 0, 0, "folder", 1);
    private static readonly SmFolderRow Other = new(Guid.CreateVersion7(), 0, 0, "other", 1);
    private static readonly SmItemRow First = Item("first");
    private static readonly SmItemRow Second = Item("second");

    private static SmItemRow Item(string name) =>
        new(Guid.CreateVersion7(), 0, 0, false, false, name, 1, null, null, null, Category, Folder, 0, 0, []);

    private static SmUser User(string name, params SmRule[] rules) =>
        new(name, 0, [0], [0], 0, new Dictionary<int, IReadOnlyList<SmRole>> { [0] = [new SmRole(name, rules, false, false)] }, Uniform: true);

    private static readonly SmUser Items = User("items", new SmRule(SmClass.Item, SpoOperations.Read | SpoOperations.Write | SpoOperations.Create, null));

    private static readonly SmUser Folders = User("folders", new SmRule(SmClass.Folder, SpoOperations.Read, null));

    private Task<SmWorld> WorldAsync(bool remote) =>
        SmWorld.CreateAsync(fixture.CreateDatabase(), new SmData([Category], [Folder, Other], [], [First, Second]), [Items, Folders], remote);

    private static void BothWithoutFolder(IEnumerable<SmItem> items)
    {
        var found = items.ToList();
        Assert.Equal(new[] { First.Id, Second.Id }.Order(), found.Select(item => item.Id).Order());
        Assert.All(found, item => Assert.Null(item.Folder));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReferenceToAClassWithoutAReadGrantIsEmpty(bool remote)
    {
        await using var world = await WorldAsync(remote);

        using (var space = await world.OpenAsync(Items, remote))
            BothWithoutFolder(space.Query<SmItem>().ToList());
        using (var space = await world.OpenAsync(Items, remote))
            BothWithoutFolder(space.Query<SmItem>().Include(x => x.Folder).ToList());
        using (var space = await world.OpenAsync(Items, remote))
            BothWithoutFolder(await space.Query<SmItem>().Include(x => x.Folder).ThenInclude(f => f!.Items).ToListAsync());
        using (var space = await world.OpenAsync(Items, remote))
        {
            var items = space.Query<SmItem>().ToList();
            await space.LoadAsync(items, x => x.Folder);
            BothWithoutFolder(items);
        }
        using (var space = await world.OpenAsync(Items, remote))
        {
            var one = space.GetObjectByKey<SmItem>(First.Id)!;
            space.Load(one, x => x.Folder);
            Assert.Null(one.Folder);
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADirectReadOfTheClassIsStillRefusedAlikeForKeysThatExistAndThatDoNot(bool remote)
    {
        await using var world = await WorldAsync(remote);
        using var space = await world.OpenAsync(Items, remote);
        // The empty references were loaded first: nothing of it may stay behind to answer a direct read.
        BothWithoutFolder(space.Query<SmItem>().ToList());

        foreach (var key in new[] { Folder.Id, Other.Id, Guid.CreateVersion7() })
        {
            Refused(() => space.GetObjectByKey<SmFolder>(key));
            Refused(() => space.GetObjectsByKey<SmFolder>([new SpoKeyValue(key)]));
        }
        Refused(() => space.Query<SmFolder>().ToList());
        Refused(() => space.Query<SmFolder>().Count());
        Refused(() => space.FindObject<SmFolder>(f => f.Title == "folder"));
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACollectionOfAClassWithoutAReadGrantIsEmpty(bool remote)
    {
        await using var world = await WorldAsync(remote);

        using (var space = await world.OpenAsync(Folders, remote))
            Assert.Empty(space.Query<SmFolder>().ToList().Single(f => f.Title == "folder").Items);
        using (var space = await world.OpenAsync(Folders, remote))
            Assert.Empty(space.Query<SmFolder>().Include(f => f.Items).ToList().Single(f => f.Title == "folder").Items);
        using (var space = await world.OpenAsync(Folders, remote))
        {
            var folder = space.Query<SmFolder>().ToList().Single(f => f.Title == "folder");
            await space.LoadAsync(folder, f => f.Items);
            Assert.Empty(folder.Items);
            Refused(() => space.Query<SmItem>().ToList());
        }
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASaveKeepsAReferenceThatLoadedEmpty(bool remote)
    {
        await using var world = await WorldAsync(remote);
        using (var space = await world.OpenAsync(Items, remote))
        {
            var item = space.GetObjectByKey<SmItem>(First.Id)!;
            Assert.Null(item.Folder);
            item.Amount = 5;
            await space.CommitChangesAsync();
        }

        using var system = world.System(0);
        var stored = system.GetObjectByKey<SmItem>(First.Id)!;
        Assert.Equal(5, stored.Amount);
        Assert.Equal(Folder.Id, stored.Folder?.Id);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWriteThatSetsSuchAReferenceIsRefused(bool remote)
    {
        await using var world = await WorldAsync(remote);
        using (var space = await world.OpenAsync(Items, remote))
        {
            var item = space.GetObjectByKey<SmItem>(First.Id)!;
            space.SetReference(item, x => x.Folder, Other.Id);
            item.Amount = 5;
            await Assert.ThrowsAsync<SpoAccessDeniedException>(async () => await space.CommitChangesAsync());
        }

        using var system = world.System(0);
        Assert.Equal(1, system.GetObjectByKey<SmItem>(First.Id)!.Amount);
    }

    private static void Refused(Func<object?> read) =>
        Assert.Equal(SpoAccessDeniedException.TypeNotGranted, Assert.Throws<SpoAccessDeniedException>(() => _ = read()).ReasonCode);
}
