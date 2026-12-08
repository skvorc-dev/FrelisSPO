using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Schema;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000c01")]
public partial class KsItem : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

public sealed class KsModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [KsItem.SpoMetadata];
}

/// <summary>
/// The key table <c>spo_keys</c> and its store (card P1.F16.3a, D-93) on every provider: created with the schema or by its own
/// stream, keys made on first need inside a transaction and wrapped under their parents, one active key per owner and kind,
/// tenant isolation and tombstones. The model asks for the table itself, since a model with a protected field does not activate yet.
/// </summary>
public abstract class KeyStoreTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Table = "app_spo_keys";

    private static readonly byte[] Root = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];
    private static readonly byte[] OtherRoot = new byte[32];
    private static readonly Guid Company = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private SpoModelBuilder Builder(bool tenantMode = false)
    {
        var builder = new SpoModelBuilder().AddModule<KsModule>().UseTablePrefix("app_").UseKeyTable();
        return tenantMode ? builder.UseTenantMode() : builder;
    }

    // A model whose schema exists.
    private SpoModel Created(SpoModelBuilder? builder = null, Guid? tenant = null)
    {
        var model = (builder ?? Builder()).Build(NewProvider());
        using (Space(model, tenant))
        {
        }
        return model;
    }

    private ISpoObjectSpace Space(SpoModel model, Guid? tenant = null) =>
        tenant is { } id ? Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.TenantId = id)) : Open(model);

    private static KeyStore.Slot Person(object? row = null, Guid company = default) =>
        KeyStore.Slot.Person(KsItem.SpoMetadata.Id, row ?? Guid.NewGuid(), company);

    private static Task<T> InBlock<T>(ISpoObjectSpace space, Func<KeyStore, ISpoConnection, ISpoTransaction, Func<SpoSavepoint>, CancellationToken, Task<T>> work) =>
        ((SpoObjectSpace)space).RunInBlockOnKeyStoreAsync(work, CancellationToken.None);

    private static Task<KeyRecord?> Ensure(ISpoObjectSpace space, KeyStore.Slot slot, byte[]? root = null) =>
        InBlock(space, (store, connection, transaction, savepoint, ct) =>
            store.GetOrCreateAsync(true, connection, transaction, savepoint, slot, root ?? Root, ct).AsTask());

    private static async Task<KeyRecord> GetOrCreate(ISpoObjectSpace space, KeyStore.Slot slot) =>
        (await space.ExecuteInTransactionAsync(_ => Ensure(space, slot)))!;

    private static Task<KeyRecord?> Find(ISpoObjectSpace space, Guid keyId) => space.ExecuteInTransactionAsync(_ =>
        InBlock(space, (store, connection, _, _, ct) => store.FindAsync(true, connection, keyId, ct).AsTask()));

    private static Task<KeyRecord?> FindActive(ISpoObjectSpace space, KeyStore.Slot slot) => space.ExecuteInTransactionAsync(_ =>
        InBlock(space, (store, connection, _, _, ct) => store.FindActiveAsync(true, connection, slot, ct).AsTask()));

    private static Task<byte[]?> Unwrapped(ISpoObjectSpace space, KeyRecord record, byte[] parent) => space.ExecuteInTransactionAsync(_ =>
        InBlock(space, (store, _, _, _, _) =>
        {
            var key = new byte[32];
            return Task.FromResult(store.TryUnwrap(record, parent, key) ? key : null);
        }));

    private long Rows(SpoModel model, params (string Column, object Value)[] where)
    {
        SpoPredicate? predicate = null;
        foreach (var (column, value) in where)
        {
            var equal = new SpoComparisonPredicate(column, SpoComparisonOperator.Equal, value);
            predicate = predicate is null ? equal : new SpoAndPredicate(predicate, equal);
        }
        using var connection = OpenConnection(model.Provider);
        return connection.Count(new SpoQuery(model.KeyTable!, predicate, [], null, null));
    }

    private static async Task Save(ISpoObjectSpace space, string name)
    {
        space.CreateObject<KsItem>().Name = name;
        await space.CommitChangesAsync();
    }

    [ConformanceFact]
    public void CreateOrCheckCreatesTheTableWithItsKeyAndUniqueIndexAndCheckOnlyAcceptsIt()
    {
        var model = Created();

        Assert.Contains(Table, Db.TableNames());
        Assert.Equal(model.KeyTable!.Columns.Select(static c => c.Name), Db.ColumnNames(Table));
        Assert.Equal(KeyTable.TenantId, Db.PrimaryKeyColumn(Table));
        var index = Assert.Single(model.KeyTable.Indexes);
        Assert.NotNull(Db.IndexDescription(Table, index.Name));
        // The unique key of the active keys leads with the tenant, in tenant mode and without it.
        Assert.Equal([KeyTable.TenantId, KeyTable.Owner, KeyTable.Kind], index.Columns);
        Assert.True(index.IsUnique);

        using (Open(Builder().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider())))
        {
        }
    }

    [ConformanceFact]
    public void OnlyAModelThatNeedsKeysHasTheTableAndNoEntityMapsToIt()
    {
        var plain = new SpoModelBuilder().AddModule<KsModule>().UseTablePrefix("app_").Build(NewProvider());
        var keyed = Builder().Build(NewProvider());

        Assert.Null(plain.KeyTable);
        Assert.DoesNotContain(plain.Schema.Tables, t => t.Name == Table);
        Assert.DoesNotContain(KeyTable.Stream, plain.Streams);
        Assert.Contains(KeyTable.Stream, keyed.Streams);
        // The table belongs to no class of the model, so Query<T>() has no way to it.
        Assert.Equal([typeof(KsItem).FullName], keyed.Entities.Select(static e => e.ClrName));
    }

    private sealed class Ops(Action<SpoMigrationBuilder> up) : SpoMigration
    {
        protected override void Up(SpoMigrationBuilder m) => up(m);
    }

    [ConformanceFact]
    public void ItsOwnStreamCreatesTheTableAsTheModelHasIt()
    {
        var app = new SpoMigrationRegistration("app", 1, "M1", new Ops(m =>
        {
            var table = new SpoModelBuilder().AddModule<KsModule>().Build(NewProvider()).Schema.Tables.Single(t => t.Name == "KsItem");
            m.CreateTable(table.Name, table.Columns.Select(c => new SpoMigrationColumn(c.Name, c.StorageType, c.IsNullable)
            {
                MaxLength = c.MaxLength,
                Format = c.StorageType == SpoStorageType.Guid ? c.GuidFormat.ToString() : null,
            }), table.PrimaryKey);
        }), null, false);
        var model = Builder().UseSchemaMode(SpoSchemaMode.Migrate).UseMigrations([app]).Build(NewProvider());

        Assert.Contains(model.MigrationPlan.Migrations, m => m.Stream == KeyTable.Stream && m.Version == 1);
        SpoMigrationVerifier.ReplayMatchesModel(model, NewProvider().HasConnectionSource ? null : Db.ConnectionString);
    }

    [ConformanceFact]
    public async Task APurposeKeyIsMadeOnceUnderTheTenantRoot()
    {
        var model = Created();
        using var space = Open(model);

        var key = await GetOrCreate(space, KeyStore.Slot.Purpose(KeyKind.Privacy, Guid.Empty));
        var again = await GetOrCreate(space, KeyStore.Slot.Purpose(KeyKind.Privacy, Guid.Empty));
        var other = await GetOrCreate(space, KeyStore.Slot.Purpose(KeyKind.Retention, Guid.Empty));

        Assert.Equal((KeyKind.Privacy, string.Empty, Guid.Empty, KeyState.Active), (key.Kind, key.Owner, key.ParentId, key.State));
        Assert.Equal(7, key.Id.Version);
        Assert.Equal(DateTimeKind.Utc, key.Created.Kind);
        Assert.Equal(key.Id, again.Id);
        Assert.NotEqual(key.Id, other.Id);
        var bytes = await Unwrapped(space, key, Root);
        Assert.NotNull(bytes);
        Assert.NotEqual(bytes, await Unwrapped(space, other, Root));
        Assert.Null(await Unwrapped(space, key, OtherRoot));
        Assert.Equal(2, Rows(model));
    }

    [ConformanceFact]
    public async Task KeysOfACompanyHangUnderItsCompanyKey()
    {
        var model = Created();
        using var space = Open(model);

        var purpose = await GetOrCreate(space, KeyStore.Slot.Purpose(KeyKind.Search, Company));
        var owned = await GetOrCreate(space, Person(company: Company));
        var free = await GetOrCreate(space, Person());
        var company = (await FindActive(space, KeyStore.Slot.Company(Company)))!;

        Assert.Equal((KeyKind.Company, Company.ToString("D"), Guid.Empty), (company.Kind, company.Owner, company.ParentId));
        Assert.Equal(company.Id, purpose.ParentId);
        // A person of a company-owned class belongs to the company; a person of the tenant may be referred to from any company.
        Assert.Equal(company.Id, owned.ParentId);
        Assert.Equal(Guid.Empty, free.ParentId);
        var companyKey = (await Unwrapped(space, company, Root))!;
        Assert.NotNull(await Unwrapped(space, purpose, companyKey));
        Assert.NotNull(await Unwrapped(space, owned, companyKey));
        Assert.Null(await Unwrapped(space, owned, Root));
        Assert.NotNull(await Unwrapped(space, free, Root));
        Assert.Equal(1, Rows(model, (KeyTable.Kind, (int)KeyKind.Company)));
    }

    [ConformanceFact]
    public async Task ARootThatCannotUnwrapTheCompanyKeyMakesNothing()
    {
        var model = Created();
        using var space = Open(model);
        await GetOrCreate(space, KeyStore.Slot.Purpose(KeyKind.Privacy, Company));

        var made = await space.ExecuteInTransactionAsync(_ => Ensure(space, Person(company: Company), OtherRoot));

        Assert.Null(made);
        Assert.Equal(2, Rows(model));
    }

    [ConformanceFact]
    public async Task AKeyMadeInATransactionThatRollsBackDoesNotExist()
    {
        var model = Created();
        using var space = Open(model);
        var person = Person();

        await Assert.ThrowsAsync<NotSupportedException>(() => space.ExecuteInTransactionAsync(async _ =>
        {
            Assert.NotNull(await Ensure(space, person));
            throw new NotSupportedException("rolled back by the test");
        }));

        Assert.Null(await FindActive(space, person));
        Assert.Equal(0, Rows(model));
    }

    [ConformanceFact]
    public async Task TheInsertThatLosesReadsTheWinnersKeyAndItsTransactionGoesOn()
    {
        var model = Created();
        using var space = Open(model);
        var person = Person();
        var winner = await GetOrCreate(space, person);

        // The loser did not see the key when it looked, so it inserts and meets the unique index.
        var loser = await space.ExecuteInTransactionAsync(async _ =>
        {
            var key = await InBlock(space, (store, connection, transaction, savepoint, ct) =>
                store.CreateAsync(true, connection, transaction, savepoint(), person, Guid.Empty, Root, ct).AsTask());
            await Save(space, "after the lost insert");
            return key;
        });

        Assert.Equal(winner.Id, loser.Id);
        Assert.Equal(1, Rows(model, (KeyTable.State, (int)KeyState.Active)));
        Assert.Equal(1, Rows(model));
        Assert.Single(await space.Query<KsItem>().ToListAsync());
    }

    [ConformanceFact]
    public async Task TwoObjectSpacesMakingTheFirstKeyOfOnePersonEndWithOneActiveKeyAndBothSaveSucceed()
    {
        var model = Created();
        var person = Person();
        using var first = Open(model);
        using var second = Open(model);
        var made = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var one = Task.Run(() => first.ExecuteInTransactionAsync(async _ =>
        {
            var key = (await Ensure(first, person))!;
            await Save(first, "first");
            made.TrySetResult();
            await release.Task;
            return key;
        }));
        await Task.WhenAny(made.Task, one);
        var two = Task.Run(() => second.ExecuteInTransactionAsync(async _ =>
        {
            var key = (await Ensure(second, person))!;
            await Save(second, "second");
            return key;
        }));
        // The second one now waits in the database for the first: for its write lock, or at the unique index.
        await Task.WhenAny(two, Task.Delay(TimeSpan.FromMilliseconds(500)));
        release.SetResult();
        var keys = await Task.WhenAll(one, two);

        Assert.Equal(keys[0].Id, keys[1].Id);
        Assert.Equal(1, Rows(model, (KeyTable.State, (int)KeyState.Active)));
        Assert.Equal(1, Rows(model));
        Assert.Equal(2, await first.Query<KsItem>().CountAsync());
    }

    [ConformanceFact]
    public async Task ADestroyedKeyStaysAsATombstoneWithItsTimeAndReason()
    {
        var model = Created();
        using var space = Open(model);
        var person = Person();
        var key = await GetOrCreate(space, person);

        Task<bool> Destroy(Guid id, string reason) => space.ExecuteInTransactionAsync(_ =>
            InBlock(space, (store, connection, transaction, _, ct) => store.DestroyAsync(true, connection, transaction, id, reason, ct).AsTask()));

        Assert.True(await Destroy(key.Id, "erasure request 17"));
        Assert.False(await Destroy(key.Id, "a second reason"));
        Assert.False(await Destroy(Guid.CreateVersion7(), "no such key"));
        await Assert.ThrowsAsync<ArgumentException>(() => Destroy(key.Id, " "));
        await Assert.ThrowsAsync<ArgumentException>(() => Destroy(key.Id, new string('r', KeyTable.ReasonLength + 1)));

        var tombstone = (await Find(space, key.Id))!;
        Assert.Equal((KeyState.Destroyed, "erasure request 17"), (tombstone.State, tombstone.Reason));
        Assert.Null(tombstone.Wrapped);
        Assert.NotNull(tombstone.DestroyedAt);
        Assert.Equal(key.Created, tombstone.Created);
        Assert.Null(await Unwrapped(space, tombstone, Root));
        Assert.Null(await FindActive(space, person));

        // A new value of that person gets a new key; the tombstone stays beside it.
        var next = await GetOrCreate(space, person);
        Assert.NotEqual(key.Id, next.Id);
        Assert.Equal(2, Rows(model));
        Assert.Equal(KeyState.Destroyed, (await Find(space, key.Id))!.State);
    }

    [ConformanceFact]
    public async Task EachTenantHasItsOwnKeysAndACopiedRowDoesNotUnwrap()
    {
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        var model = Created(Builder(tenantMode: true), one);
        var person = Person();
        using var first = Space(model, one);
        using var second = Space(model, two);

        var mine = await GetOrCreate(first, person);
        Assert.Null(await Find(second, mine.Id));
        Assert.Null(await FindActive(second, person));
        var theirs = await GetOrCreate(second, person);

        Assert.NotEqual(mine.Id, theirs.Id);
        Assert.Equal(1, Rows(model, (KeyTable.TenantId, one)));
        Assert.Equal(1, Rows(model, (KeyTable.TenantId, two)));

        // Someone with the database copies the row into the other tenant.
        using (var connection = OpenConnection(model.Provider))
        using (var transaction = connection.BeginTransaction())
        {
            connection.Insert(transaction, model.KeyTable!,
                [two, mine.Id, (int)mine.Kind, mine.Owner + "-copy", mine.ParentId, mine.Wrapped, (int)mine.State, mine.Created, null, null]);
            transaction.Commit();
        }
        var copied = (await Find(second, mine.Id))!;
        Assert.Null(await Unwrapped(second, copied, Root));
        Assert.NotNull(await Unwrapped(first, mine, Root));
    }

    [ConformanceFact]
    public async Task AnOwnerTooLongForTheTableIsRefusedWithoutShowingIt()
    {
        var model = Created();
        using var space = Open(model);
        var marker = "Zq7-marker-person" + new string('x', KeyTable.OwnerLength);

        var error = await Assert.ThrowsAsync<SpoValueException>(() => GetOrCreate(space, Person(marker)));

        Assert.Equal(SpoValueException.KeyTooLongCode, error.Code);
        Assert.DoesNotContain("Zq7-marker", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, Rows(model));
    }

    [ConformanceFact]
    public async Task TheTraceShowsNoOwnerNoReasonAndNoKeyByte()
    {
        var trace = new RecordingTrace();
        var model = Created(Builder().UseTrace(trace));
        using var space = Open(model);
        var person = Person("Zq7-marker-person", Company);
        trace.Clear();

        var key = await GetOrCreate(space, person);
        await space.ExecuteInTransactionAsync(_ => InBlock(space, (store, connection, transaction, _, ct) =>
            store.DestroyAsync(true, connection, transaction, key.Id, "Zq7-marker-reason", ct).AsTask()));

        Assert.Contains(trace.Entries, e => e.Command?.Sql.Contains(Table, StringComparison.Ordinal) == true);
        var shown = string.Join("\n", trace.Entries.Select(static e => e.Command?.Sql + "\n" + e.Message + "\n" + e));
        Assert.DoesNotContain("Zq7-marker", shown, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexString(Root), shown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToHexString(key.Wrapped!), shown, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(key.Wrapped!), shown, StringComparison.Ordinal);
    }
}
