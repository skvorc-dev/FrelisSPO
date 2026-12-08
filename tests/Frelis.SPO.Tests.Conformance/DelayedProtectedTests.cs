using System.Text.RegularExpressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A data subject whose two big values are delayed and protected; the e-mail is searchable too.</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0011"), SpoDataSubject]
public partial class DpPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(2), SpoDelayed, SpoGdpr] public partial string? Memo { get; set; }
    [SpoField(3), SpoDelayed, SpoGdpr(Searchable = true, Normalize = SpoNormalize.TrimCaseFold)] public partial string? Email { get; set; }
}

public sealed class DelayedProtectedModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DpPerson.SpoMetadata];
}

/// <summary>
/// A delayed field that is also protected or searchable (card P1.F5e.8): left out of the default
/// select, loaded and opened on the first read, erased with its key, found through its hash without loading it, in nested ObjectSpaces and after a rollback.
/// </summary>
public abstract class DelayedProtectedTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string MemoPlain = "MEMO-plain-value-7a1c";
    private const string EmailPlain = "Person.Plain@Example.test";

    private static readonly byte[] RootKey = [.. Enumerable.Range(61, 32).Select(i => (byte)i)];

    private readonly RecordingTrace _trace = new();

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private SpoModel Model() =>
        new SpoModelBuilder().AddModule<DelayedProtectedModule>().UseTablePrefix("dp_")
            .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).UseTrace(_trace).Build(NewProvider());

    private ISpoObjectSpace Space(SpoModel model) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b => b.UserId = "alice"));

    private Guid SeedPerson(SpoModel model)
    {
        using var space = Space(model);
        var person = space.CreateObject<DpPerson>();
        (person.Name, person.Memo, person.Email) = ("ann", MemoPlain, EmailPlain);
        space.CommitChanges();
        return person.Id;
    }

    private List<string> ReadSql() =>
        [.. _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Get or SpoTraceOperation.Query or SpoTraceOperation.Load })
            .Select(e => e.Command!.Sql)];

    private static bool Names(string sql, string column) => Regex.IsMatch(sql, @"\b" + column + @"\b");

    private (SchemaTable Table, IReadOnlyList<object?> Row) Raw<T>(SpoModel model, Guid id)
        where T : SPOLiteObject
    {
        var info = model.FindEntity(typeof(T).FullName!)!;
        var table = info.Table.StoredTable ?? info.Table;
        using var connection = OpenConnection(model.Provider);
        return (table, connection.ReadRow(table, new SpoKeyValue(id)) ?? throw new InvalidOperationException("no row"));
    }

    private byte[]? Stored<T>(SpoModel model, Guid id, string column)
        where T : SPOLiteObject
    {
        var (table, row) = Raw<T>(model, id);
        return (byte[]?)row[table.Columns.ToList().FindIndex(c => c.Name == column)];
    }

    private static Guid KeyIdOf(byte[] stored) => new(stored.AsSpan(1, 16), bigEndian: true);

    private string EverythingTraced() =>
        string.Join("\n", _trace.Entries.Select(e => e.Command is null ? "" : e.Command.Sql + string.Join(',', e.Command.Parameters.Select(static p => p.Name))));

    [ConformanceFact]
    public void AProtectedDelayedColumnIsNotInTheDefaultSelectAndLoadsOpenedOnTheFirstRead()
    {
        var model = Model();
        var id = SeedPerson(model);
        using var space = Space(model);
        _trace.Clear();

        var person = space.GetObjectByKey<DpPerson>(id)!;
        var first = Assert.Single(ReadSql(), s => s.Contains("DpPerson", StringComparison.Ordinal));
        Assert.False(Names(first, "Memo"));
        Assert.False(Names(first, "Email"));
        Assert.False(space.IsDelayedLoaded(person, nameof(DpPerson.Memo)));

        _trace.Clear();
        Assert.Equal(MemoPlain, person.Memo);
        Assert.Equal(EmailPlain, person.Email);
        Assert.True(space.IsDelayedLoaded(person, nameof(DpPerson.Memo)));
        Assert.DoesNotContain(MemoPlain, EverythingTraced(), StringComparison.Ordinal);
        Assert.DoesNotContain(EmailPlain, EverythingTraced(), StringComparison.OrdinalIgnoreCase);

        // On disk both are bytes, never the plain value.
        Assert.Equal(1, Stored<DpPerson>(model, id, "Memo")![0]);
        Assert.Equal(1, Stored<DpPerson>(model, id, "Email")![0]);
    }

    [ConformanceFact]
    public async Task ADestroyedKeyReadsAsErasedAndNeverAsCiphertext()
    {
        var model = Model();
        var id = SeedPerson(model);
        var key = KeyIdOf(Stored<DpPerson>(model, id, "Memo")!);
        using (var space = Space(model))
        {
            Assert.True(await space.ExecuteInTransactionAsync(_ => ((SpoObjectSpace)space).RunInBlockOnKeyChainAsync(
                (chain, connection, transaction, savepoint, tenant, ct) => chain.DestroyAsync(true, connection, transaction, savepoint, tenant, key, "erasure request", ct).AsTask(),
                CancellationToken.None)));
        }

        using var read = Space(model);
        var person = read.GetObjectByKey<DpPerson>(id)!;
        Assert.False(read.IsDelayedLoaded(person, nameof(DpPerson.Memo)));
        Assert.Null(person.Memo);
        Assert.Null(person.Email);
        Assert.True(read.IsErased(person, nameof(DpPerson.Memo)));
        Assert.True(read.IsErased(person, nameof(DpPerson.Email)));
        Assert.False(read.IsErased(person, nameof(DpPerson.Name)));
        Assert.Equal("ann", person.Name);
    }

    [ConformanceFact]
    public void TheHashFindsTheRowWithoutLoadingTheDelayedValueAndAWriteUpdatesBoth()
    {
        var model = Model();
        var id = SeedPerson(model);
        var cipherBefore = Stored<DpPerson>(model, id, "Email")!;
        var hashBefore = Stored<DpPerson>(model, id, "Email__h")!;

        using (var space = Space(model))
        {
            _trace.Clear();
            var found = space.Query<DpPerson>().Single(p => p.Email == "  person.plain@example.test ");
            Assert.Equal("ann", found.Name);
            Assert.False(space.IsDelayedLoaded(found, nameof(DpPerson.Email))); // found by the hash, not loaded
            Assert.DoesNotContain(ReadSql(), s => Names(s, "Memo"));
            Assert.DoesNotContain(EmailPlain, EverythingTraced(), StringComparison.OrdinalIgnoreCase);

            // A write without a read: the ciphertext and the hash both change, and nothing was loaded.
            _trace.Clear();
            found.Email = "second@example.test";
            space.CommitChanges();
            Assert.DoesNotContain(ReadSql(), s => s.Contains("DpPerson", StringComparison.Ordinal) && Names(s, "Email"));
        }

        Assert.NotEqual(cipherBefore, Stored<DpPerson>(model, id, "Email"));
        Assert.NotEqual(hashBefore, Stored<DpPerson>(model, id, "Email__h"));
        using var again = Space(model);
        Assert.Empty(again.Query<DpPerson>().Where(p => p.Email == EmailPlain).ToList());
        var second = again.Query<DpPerson>().Single(p => p.Email == "SECOND@example.test");
        Assert.Equal("second@example.test", second.Email);
    }

    [ConformanceFact]
    public void ANestedObjectSpaceLoadsAProtectedDelayedValueWhetherOrNotTheParentLoadedIt()
    {
        var model = Model();
        var id = SeedPerson(model);

        using (var parent = Space(model))
        {
            var person = parent.GetObjectByKey<DpPerson>(id)!;
            using var child = parent.CreateNestedObjectSpace();
            var copy = child.GetObject(person);
            Assert.False(child.IsDelayedLoaded(copy, nameof(DpPerson.Memo)));
            Assert.Equal(MemoPlain, copy.Memo);
            Assert.True(parent.IsDelayedLoaded(person, nameof(DpPerson.Memo))); // the child loads it through the root, so the root has it too
        }

        using (var parent = Space(model))
        {
            var person = parent.GetObjectByKey<DpPerson>(id)!;
            Assert.Equal(MemoPlain, person.Memo);
            using var child = parent.CreateNestedObjectSpace();
            var copy = child.GetObject(person);
            Assert.True(child.IsDelayedLoaded(copy, nameof(DpPerson.Memo))); // copied loaded
            Assert.Equal(MemoPlain, copy.Memo);
            copy.Memo = "changed in the child";
            child.CommitChanges();
            Assert.Equal("changed in the child", person.Memo);
            parent.CommitChanges();
        }

        using var read = Space(model);
        Assert.Equal("changed in the child", read.GetObjectByKey<DpPerson>(id)!.Memo);
    }

    [ConformanceFact]
    public void ARollbackOfAProtectedDelayedWriteReturnsTheSlotToNotLoaded()
    {
        var model = Model();
        var id = SeedPerson(model);
        using var space = Space(model);
        var person = space.GetObjectByKey<DpPerson>(id)!;
        person.Memo = "never saved";

        space.Rollback();

        Assert.False(space.IsDelayedLoaded(person, nameof(DpPerson.Memo)));
        Assert.Equal(MemoPlain, person.Memo);
    }
}
