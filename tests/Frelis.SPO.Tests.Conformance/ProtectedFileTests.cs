using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum PfcStores { Base, Disk, App }

/// <summary>A data subject whose own file property is personal data.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000f51"), SpoDataSubject]
public partial class PfcPerson : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    [SpoField(2), SpoAssociation("PfcPerson-Passport"), SpoGdpr] public partial SpoFile? Passport { get; set; }
}

/// <summary>A class whose files belong to the person it refers to, to the privacy key, or to nobody in particular.</summary>
[SpoEntity("019ab5e2-7c00-7d1e-9f00-000000000f52")]
public partial class PfcCase : SPOBaseObject
{
    [SpoField(1), SpoAssociation("PfcPerson-Cases")] public partial PfcPerson? Person { get; set; }

    [SpoField(2), SpoAssociation("PfcCase-Scan"), SpoGdpr] public partial SpoFile? Scan { get; set; }

    [SpoField(3), SpoAssociation("PfcCase-Contract"), SpoPrivacy] public partial SpoFile? Contract { get; set; }

    [SpoField(4), SpoAssociation("PfcCase-Open")] public partial SpoFile? Open { get; set; }
}

public sealed class PfcModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [PfcPerson.SpoMetadata, PfcCase.SpoMetadata];
}

/// <summary>
/// Card P1.F5d.11 (D-93, the cipher of card P1.F16.2b): the content of a file property marked <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> is stored
/// encrypted in every store (the database pieces, a folder, an application's store) and read back plain; the row's size and hash describe the plain
/// content; a changed, cut-off, extended or foreign stored content fails closed; a destroyed key is the erased error; rotations keep it readable; a
/// move keeps the stored bytes. On every provider with the real key chain, in tenant mode.
/// </summary>
public abstract class ProtectedFileTests : ConformanceTests, IDisposable
{
    private const string Marker = "PLAIN-MARKER-7d1e9f";
    private const int Chunk = 1024 * 1024;
    private const int Header = 61;
    private const int Tag = 16;

    private static readonly Guid TenantA = new("aaaaaaaa-0000-7000-8000-0000000000f1");
    private static readonly Guid TenantB = new("bbbbbbbb-0000-7000-8000-0000000000f2");
    private static readonly byte[] RootOne = [.. Enumerable.Range(40, 32).Select(static i => (byte)i)];
    private static readonly byte[] RootTwo = [.. Enumerable.Range(140, 32).Select(static i => (byte)i)];

    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-pf-" + Guid.CreateVersion7().ToString("N"));
    private readonly FcStore app = new();
    private readonly Roots roots = new(RootOne);
    private readonly List<IDisposable> opened = [];

    protected ProtectedFileTests(ProviderFixture fixture)
        : base(fixture)
    {
    }

    void IDisposable.Dispose()
    {
        foreach (var one in opened)
            one.Dispose();
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
        Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class Roots(byte[] current) : ISpoTenantKeyProvider
    {
        public byte[]? Current { get; set; } = current;

        public byte[]? GetRootKey(Guid tenantId) => Current is null ? null : (byte[])Current.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult(GetRootKey(tenantId));
    }

    private SpoModelBuilder Builder(PfcStores into) => new SpoModelBuilder().AddModule<PfcModule>().UseTenantMode()
        .UseFileStorage<PfcStores>(f => f.AddDatabase(PfcStores.Base).AddFileSystem(PfcStores.Disk, root).Add(PfcStores.App, app).Default(into));

    // A fresh model has a fresh key cache, so it sees what another one destroyed or rotated.
    private SpoModel Model(PfcStores into = PfcStores.Base)
    {
        var model = Builder(into).UseTenantKeys(roots, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    private ISpoObjectSpaceFactory Factory(PfcStores into = PfcStores.Base, int? batchSize = null, RecordingTrace? trace = null)
    {
        var builder = Builder(into);
        if (trace is not null)
            builder.UseTrace(trace);
        var factory = Db.CreateFactory(builder.Define(), o =>
        {
            o.UseTenantKeys(roots);
            o.BatchSize = batchSize;
            o.AllowSystemObjectSpace = true;
        });
        opened.Add((IDisposable)factory);
        return factory;
    }

    private ISpoObjectSpace Space(SpoModel model, Guid? tenant = null) =>
        Db.OpenObjectSpace(model, SpoExecutionContext.Create(b =>
        {
            b.UserId = "alice";
            b.TenantId = tenant ?? TenantA;
        }));

    private static ISpoObjectSpace System(ISpoObjectSpaceFactory factory, Guid? tenant = null) =>
        factory.CreateSystemObjectSpace("protected file test", SpoTenantScope.ForTenant(tenant ?? TenantA));

    private static string Reason => "protected file test";

    // Text that holds the marker again and again, to the length asked for.
    private static byte[] Content(int length)
    {
        var text = new StringBuilder();
        while (text.Length < length)
            text.Append(Marker).Append(' ');
        return Encoding.ASCII.GetBytes(text.ToString(0, length));
    }

    private static long StoredLength(long plain) => Header + plain + (plain == 0 ? 1 : (plain + Chunk - 1) / Chunk) * Tag;

    private static byte[] ReadAll(Stream content)
    {
        using (content)
        {
            var copy = new MemoryStream();
            content.CopyTo(copy);
            return copy.ToArray();
        }
    }

    private static async Task<byte[]> ReadAllAsync(Task<Stream> open)
    {
        await using var content = await open;
        var copy = new MemoryStream();
        await content.CopyToAsync(copy);
        return copy.ToArray();
    }

    // A person with a passport, and a case of that person with a scan, a contract and an open file, each holding the content given.
    private static async Task<(Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open)> SeedAsync(ISpoObjectSpace space, byte[] content, bool async = true)
    {
        var person = space.CreateObject<PfcPerson>();
        person.Name = "Ada";
        var @case = space.CreateObject<PfcCase>();
        @case.Person = person;
        // Empty content has no type of its own, so it goes under a name without a text extension.
        var extension = content.Length == 0 ? ".bin" : ".txt";
        SpoFile File(string name) => SpoFile.FromStream(space, new MemoryStream(content), name + extension);
        person.Passport = File("passport");
        @case.Scan = File("scan");
        @case.Contract = File("contract");
        @case.Open = File("open");
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();
        return (person.Id, @case.Id, person.Passport.Id, @case.Scan.Id, @case.Contract.Id, @case.Open.Id);
    }

    // Where the content of a file lies in a store outside the database: under the locator its row names (card P1.CR.13); a locator itself stays as it is.
    private Guid Loc(Guid id)
    {
        foreach (var tenant in new[] { TenantA, TenantB })
        {
            using var space = Space(Model(), tenant);
            if (space.GetObjectByKey<SpoFile>(id) is { } file)
                return file.StoredContentId;
        }
        return id;
    }

    // The bytes a store holds for a file: the pieces in order, the file on disk, or what the application store keeps.
    private byte[] Stored(PfcStores store, Guid id) => StoredAt(store, Loc(id));

    private byte[] StoredAt(PfcStores store, Guid locator)
    {
        switch (store)
        {
            case PfcStores.App:
                return app.Content[locator];
            case PfcStores.Disk:
                return File.ReadAllBytes(Directory.GetFiles(root, locator.ToString("N"), SearchOption.AllDirectories).Single());
            default:
                var all = new MemoryStream();
                foreach (var row in Db.Rows($"SELECT \"Data\" FROM \"spo_file_content\" WHERE \"FileId\" = {Db.GuidLiteral(locator)} ORDER BY \"Seq\""))
                    all.Write((byte[])row[0]!);
                return all.ToArray();
        }
    }

    private static bool HoldsMarker(byte[] bytes) => bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Marker)) >= 0;

    public static TheoryData<PfcStores, int, bool> RoundTrips => new()
    {
        { PfcStores.Base, 0, true }, { PfcStores.Base, 1, false }, { PfcStores.Base, 5000, true }, { PfcStores.Base, Chunk, true }, { PfcStores.Base, Chunk + 1, false },
        { PfcStores.Disk, 0, false }, { PfcStores.Disk, 1, true }, { PfcStores.Disk, 5000, false }, { PfcStores.Disk, Chunk + 1, true },
        { PfcStores.App, 0, true }, { PfcStores.App, 5000, false }, { PfcStores.App, Chunk, false },
    };

    [ConformanceTheory]
    [MemberData(nameof(RoundTrips))]
    public async Task ContentIsStoredEncryptedInEveryStoreAndReadsBackPlain(PfcStores store, int length, bool async)
    {
        var content = Content(length);
        var model = Model(store);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var space = Space(model))
            ids = await SeedAsync(space, content, async);

        using var read = Space(Model(store));
        foreach (var id in new[] { ids.Passport, ids.Scan, ids.Contract })
        {
            var file = read.GetObjectByKey<SpoFile>(id)!;
            // The row describes the plain content; the store holds the encrypted form, whose length the format gives, without the marker.
            Assert.Equal((store.ToString(), (long)length), (file.Store, file.Size));
            Assert.Equal(SHA256.HashData(content), file.Sha256);
            var stored = Stored(store, id);
            Assert.Equal(StoredLength(length), stored.LongLength);
            Assert.False(HoldsMarker(stored));
            Assert.Equal(content, async ? await ReadAllAsync(file.OpenReadAsync()) : ReadAll(file.OpenRead()));
            if (async)
                await file.VerifyAsync();
            else
                file.Verify();
        }
        // The file of a property without the attributes is stored as it is.
        var open = read.GetObjectByKey<SpoFile>(ids.Open)!;
        Assert.Equal(content, Stored(store, ids.Open));
        Assert.Equal(content, ReadAll(open.OpenRead()));
    }

    [ConformanceTheory]
    [InlineData(PfcStores.App)]
    [InlineData(PfcStores.Disk)]
    [InlineData(PfcStores.Base)]
    public async Task AChangedByteInTheStoredContentFailsTheReadAndTheCheck(PfcStores store)
    {
        var content = Content(3000);
        Guid scan;
        using (var space = Space(Model(store)))
            scan = (await SeedAsync(space, content)).Scan;
        var stored = Stored(store, scan);
        stored[Header + 100] ^= 0x20;
        Replace(store, scan, stored);

        using var read = Space(Model(store));
        var file = read.GetObjectByKey<SpoFile>(scan)!;
        var failure = await Assert.ThrowsAsync<SpoCiphertextInvalidException>(() => ReadAllAsync(file.OpenReadAsync()));
        Assert.Equal("SPO1316", failure.Code);
        Assert.DoesNotContain(Marker, failure.ToString(), StringComparison.Ordinal);
        Assert.Throws<SpoCiphertextInvalidException>(() => ReadAll(file.OpenRead()));
        await Assert.ThrowsAsync<SpoCiphertextInvalidException>(() => file.VerifyAsync());
    }

    // Writes stored bytes back where the store keeps them.
    private void Replace(PfcStores store, Guid id, byte[] bytes)
    {
        switch (store)
        {
            case PfcStores.App:
                app.Content[Loc(id)] = bytes;
                break;
            case PfcStores.Disk:
                File.WriteAllBytes(Directory.GetFiles(root, Loc(id).ToString("N"), SearchOption.AllDirectories).Single(), bytes);
                break;
            default:
                // One piece (the tests keep the content small), found by its old bytes, which a random salt makes unique: a literal of the provider's own form.
                Db.Execute("UPDATE \"spo_file_content\" SET \"Data\" = " + Literal(bytes) + " WHERE \"Data\" = " + Literal(Stored(store, id)));
                break;
        }
    }

    private string Literal(byte[] bytes)
    {
        var hex = Convert.ToHexString(bytes);
        return NewProvider().Name switch
        {
            "PostgreSQL" => "'\\x" + hex + "'::bytea",
            "SQL Server" => "0x" + hex,
            _ => "X'" + hex + "'",
        };
    }

    [ConformanceTheory]
    [InlineData(-1)]
    [InlineData(-Tag)]
    [InlineData(1)]
    public async Task CutOffOrExtendedStoredContentFailsClosed(int change)
    {
        var content = Content(3000);
        Guid scan;
        using (var space = Space(Model(PfcStores.App)))
            scan = (await SeedAsync(space, content)).Scan;
        var stored = app.Content[Loc(scan)];
        app.Content[Loc(scan)] = change < 0 ? stored[..^-change] : [.. stored, 0x42];

        using var read = Space(Model(PfcStores.App));
        var file = read.GetObjectByKey<SpoFile>(scan)!;
        await Assert.ThrowsAsync<SpoCiphertextInvalidException>(() => ReadAllAsync(file.OpenReadAsync()));
    }

    [ConformanceFact]
    public async Task AFileCutAtAChunkBoundaryFailsAtItsEnd()
    {
        var content = Content(Chunk + 10);
        Guid scan;
        using (var space = Space(Model(PfcStores.App)))
            scan = (await SeedAsync(space, content)).Scan;
        app.Content[Loc(scan)] = app.Content[Loc(scan)][..(Header + Chunk + Tag)];

        using var read = Space(Model(PfcStores.App));
        await Assert.ThrowsAsync<SpoCiphertextInvalidException>(() => ReadAllAsync(read.GetObjectByKey<SpoFile>(scan)!.OpenReadAsync()));
    }

    [ConformanceFact]
    public async Task AnotherFilesContentPutInPlaceFailsClosed()
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var space = Space(Model(PfcStores.App)))
            ids = await SeedAsync(space, content);
        // The same person's key, the same plain content: only the file id differs, and it is bound.
        app.Content[Loc(ids.Scan)] = app.Content[Loc(ids.Passport)];

        using var read = Space(Model(PfcStores.App));
        await Assert.ThrowsAsync<SpoCiphertextInvalidException>(() => ReadAllAsync(read.GetObjectByKey<SpoFile>(ids.Scan)!.OpenReadAsync()));
        Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(ids.Passport)!.OpenReadAsync()));
    }

    [ConformanceFact]
    public async Task ADestroyedSubjectKeyIsTheErasedErrorAndThePrivacyContentStaysReadable()
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var space = Space(Model(PfcStores.Disk)))
            ids = await SeedAsync(space, content);

        var factory = Factory(PfcStores.Disk);
        using (var system = System(factory))
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<PfcPerson>(ids.Person)!, Reason);

        using var read = Space(Model(PfcStores.Disk));
        foreach (var id in new[] { ids.Passport, ids.Scan })
        {
            var file = read.GetObjectByKey<SpoFile>(id)!;
            var erased = await Assert.ThrowsAsync<SpoContentErasedException>(() => file.OpenReadAsync());
            Assert.Equal(("SPO1422", id), (erased.Code, erased.FileId));
            Assert.Throws<SpoContentErasedException>(() => file.OpenRead());
            await Assert.ThrowsAsync<SpoContentErasedException>(() => file.VerifyAsync());
        }
        Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(ids.Contract)!.OpenReadAsync()));
        Assert.Equal(content, ReadAll(read.GetObjectByKey<SpoFile>(ids.Open)!.OpenRead()));
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Base)]
    [InlineData(PfcStores.Disk)]
    [InlineData(PfcStores.App)]
    public async Task ErasureWithholdsExistingSubjectFilesAndRefusesNewOnes(PfcStores store)
    {
        var content = Content(3000);
        var model = Model(store);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var seed = Space(model))
            ids = await SeedAsync(seed, content);

        using (var system = System(Factory(store)))
        {
            var result = await system.PersonalData.EraseSubjectAsync<PfcPerson>(new SpoKeyValue(ids.Person), Reason);
            Assert.True(result.KeysDestroyed > 0);
        }

        using (var read = Space(Model(store)))
        {
            foreach (var id in new[] { ids.Passport, ids.Scan })
            {
                var file = read.GetObjectByKey<SpoFile>(id)!;
                Assert.Equal(string.Empty, file.FileName);
                Assert.True(read.IsErased(file, nameof(file.FileName)));
                await Assert.ThrowsAsync<SpoContentErasedException>(() => file.OpenReadAsync());
            }
            Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(ids.Contract)!.OpenReadAsync()));
            Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(ids.Open)!.OpenReadAsync()));
        }

        Guid copyId;
        using (var write = Space(Model(store)))
        {
            var holder = write.GetObjectByKey<PfcCase>(ids.Case)!;
            var copy = await holder.Contract!.CopyAsync(write);
            copyId = copy.Id;
            holder.Scan = copy;
            var refused = await Assert.ThrowsAsync<SpoSubjectErasedException>(() => write.CommitChangesAsync());
            Assert.Equal(nameof(PfcCase.Scan), refused.Field);
        }

        using var check = Space(Model(store));
        Assert.Null(check.GetObjectByKey<SpoFile>(copyId));
        Assert.Equal(ids.Scan, check.GetObjectByKey<PfcCase>(ids.Case)!.Scan!.Id);
    }

    [ConformanceFact]
    [EnglishMessages]
    public async Task APreReleaseFileSchemaNamesTheMissingColumnAndAsksForRecreate()
    {
        Model();
        Db.Execute("ALTER TABLE \"spo_file\" DROP COLUMN \"spo_protected_name\"");
        var factory = Factory();
        var error = await Assert.ThrowsAsync<SpoSchemaMismatchException>(() => factory.ActivateAsync());
        Assert.Contains("recreate", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(error.Differences, entry => entry is { Kind: SpoSchemaMismatchKind.MissingColumn, Column: "spo_protected_name" });
    }

    [ConformanceFact]
    public async Task AnUnavailableRootKeyIsTheTypedRefusalAndNothingPlainIsGiven()
    {
        var content = Content(3000);
        Guid scan;
        using (var space = Space(Model(PfcStores.App)))
            scan = (await SeedAsync(space, content)).Scan;

        roots.Current = null;
        using var read = Space(Model(PfcStores.App));
        var refused = await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => read.GetObjectByKeyAsync<SpoFile>(scan));
        Assert.Equal(TenantA, refused.TenantId);
        Assert.Throws<SpoTenantKeyUnavailableException>(() => read.GetObjectByKey<SpoFile>(scan));

        // A new file of an encrypted property cannot be written either: the commit fails, nothing is stored.
        var before = app.Content.Count;
        var person = read.CreateObject<PfcPerson>();
        person.Passport = await SpoFile.FromStreamAsync(read, new MemoryStream(content), "late.txt");
        await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => read.CommitChangesAsync());
        Assert.Equal(before, app.Content.Count);
    }

    [ConformanceFact]
    public void AModelWithAnEncryptedFilePropertyAndNoKeyProviderIsRefused()
    {
        var refused = Assert.Throws<SpoModelException>(() => Builder(PfcStores.Base).Build(NewProvider()));
        Assert.Equal(SpoModelException.TenantKeysMissing, refused.Code);
        Assert.Contains("Passport", refused.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public async Task ContentStaysReadableThroughARootRotationAndAPersonKeyRotation()
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) before;
        using (var space = Space(Model(PfcStores.Base)))
            before = await SeedAsync(space, content);
        var keyBefore = Stored(PfcStores.Base, before.Scan)[1..17];

        var factory = Factory();
        await factory.Keys.RotateTenantRootAsync(TenantA, RootTwo, Reason);
        roots.Current = RootTwo;
        var rotated = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason);
        Assert.True(rotated.IsComplete);
        Assert.True(rotated.ValuesMoved >= 2);
        var check = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.Equal(0, check.Kinds.Single(k => k.Kind == SpoDataKeyKind.Person).ValuesOnRetiredKeys);
        await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Privacy, Reason);

        // Content written before both rotations is readable under the replacement data keys.
        using (var read = Space(Model(PfcStores.Base)))
        {
            foreach (var id in new[] { before.Passport, before.Scan, before.Contract })
            {
                var file = read.GetObjectByKey<SpoFile>(id)!;
                Assert.NotEqual(id, file.StoredContentId);
                Assert.Equal(content, await ReadAllAsync(file.OpenReadAsync()));
            }
            // A file written afterwards for the same person uses the person's new key.
            var @case = read.GetObjectByKey<PfcCase>(before.Case)!;
            @case.Scan = await SpoFile.FromStreamAsync(read, new MemoryStream(content), "new.txt");
            await read.CommitChangesAsync();
            Assert.NotEqual(keyBefore, Stored(PfcStores.Base, @case.Scan.Id)[1..17]);
            Assert.Equal(content, await ReadAllAsync(@case.Scan.OpenReadAsync()));
        }

        // The old root opens nothing.
        roots.Current = RootOne;
        using (var old = Space(Model(PfcStores.Base)))
            await Assert.ThrowsAsync<SpoTenantKeyMismatchException>(() => ReadAllAsync(old.GetObjectByKey<SpoFile>(before.Passport)!.OpenReadAsync()));
        roots.Current = RootTwo;

        // Destroying the person's keys erases the content under the retired key and under the new one.
        using (var system = System(factory))
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<PfcPerson>(before.Person)!, Reason);
        using (var read = Space(Model(PfcStores.Base)))
        {
            await Assert.ThrowsAsync<SpoContentErasedException>(() => read.GetObjectByKey<SpoFile>(before.Passport)!.OpenReadAsync());
            await Assert.ThrowsAsync<SpoContentErasedException>(() => read.GetObjectByKey<PfcCase>(before.Case)!.Scan!.OpenReadAsync());
            Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(before.Contract)!.OpenReadAsync()));
        }
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Base)]
    [InlineData(PfcStores.Disk)]
    [InlineData(PfcStores.App)]
    public async Task KeyCheckCountsEncryptedFilesAndResumeRewritesTheirContentAndNames(PfcStores store)
    {
        var content = Content(2000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) seeded;
        using (var space = Space(Model(store)))
            seeded = await SeedAsync(space, content);
        var factory = Factory(store);
        var firstLocators = new[] { seeded.Passport, seeded.Scan }.ToDictionary(static id => id, id => Loc(id));

        var before = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.True(before.IsClean);
        var person = before.Kinds.Single(k => k.Kind == SpoDataKeyKind.Person);
        var privacy = before.Kinds.Single(k => k.Kind == SpoDataKeyKind.Privacy);
        // The files of the person's two properties are values of the person's key; the confidential one is a value of the privacy key.
        Assert.True(person.ValuesOnActiveKeys >= 2 && person.ValuesOnRetiredKeys == 0);
        Assert.True(privacy.ValuesOnActiveKeys >= 1);

        var paused = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new() { MaxBatches = 0 });

        Assert.False(paused.IsComplete);
        var after = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        var retired = after.Kinds.Single(k => k.Kind == SpoDataKeyKind.Person);
        Assert.True(retired.RetiredKeys >= 1);
        Assert.True(retired.ValuesOnRetiredKeys >= 2);
        Assert.True(retired.RowsOnRetiredKeys >= 2);
        var resumed = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new() { ResumeOnly = true });
        Assert.True(resumed.IsComplete);
        var checkedAgain = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.Equal(0, checkedAgain.Kinds.Single(k => k.Kind == SpoDataKeyKind.Person).ValuesOnRetiredKeys);

        using var read = Space(Model(store));
        foreach (var (id, name) in new[] { (seeded.Passport, "passport.txt"), (seeded.Scan, "scan.txt") })
        {
            var file = read.GetObjectByKey<SpoFile>(id)!;
            Assert.NotEqual(firstLocators[id], file.StoredContentId);
            Assert.NotEqual(StoredAt(store, firstLocators[id])[1..17], StoredAt(store, file.StoredContentId)[1..17]);
            Assert.Equal(name, file.FileName);
            Assert.Equal(content, await ReadAllAsync(file.OpenReadAsync()));
        }
    }

    [ConformanceFact]
    public async Task InterruptedExternalRotationKeepsTheOldLocatorAndContentReadable()
    {
        var content = Content(3000);
        var clock = new FakeTime(DateTimeOffset.UtcNow - TimeSpan.FromHours(2));
        app.Clock = clock;
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var seed = Space(Model(PfcStores.App)))
            ids = await SeedAsync(seed, content);
        var oldLocator = Loc(ids.Passport);
        var oldBytes = app.Content[oldLocator].ToArray();
        var factory = Factory(PfcStores.App);

        app.InterruptsWrites = true;
        var result = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason);
        Assert.False(result.IsComplete);
        Assert.Equal(2, result.ValuesNotMoved);
        Assert.Equal(oldBytes, app.Content[Loc(ids.Passport)]);
        Assert.Equal(4, app.Content.Count);
        using (var read = Space(Model(PfcStores.App)))
        {
            var file = read.GetObjectByKey<SpoFile>(ids.Passport)!;
            Assert.Equal(oldLocator, file.StoredContentId);
            Assert.Equal("passport.txt", file.FileName);
            Assert.Equal(content, await ReadAllAsync(file.OpenReadAsync()));
        }

        using var holder = Space(Model(PfcStores.App));
        var previouslyLoaded = holder.GetObjectByKey<SpoFile>(ids.Passport)!;
        app.InterruptsWrites = false;
        clock.Now += TimeSpan.FromHours(2);
        var resumed = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason, new() { ResumeOnly = true });
        Assert.True(resumed.IsComplete);
        using var reloaded = Space(Model(PfcStores.App));
        var rotated = reloaded.GetObjectByKey<SpoFile>(ids.Passport)!;
        Assert.NotEqual(oldLocator, rotated.StoredContentId);
        Assert.Equal(content, await ReadAllAsync(rotated.OpenReadAsync()));

        using (var system = factory.CreateSystemObjectSpace(Reason, SpoTenantScope.AllTenants))
            await system.Files.CleanupOrphanFilesAsync(TimeSpan.FromHours(1));
        Assert.False(app.Content.ContainsKey(oldLocator));
        Assert.True(app.Content.ContainsKey(rotated.StoredContentId));
        Assert.Equal(content, await ReadAllAsync(previouslyLoaded.OpenReadAsync()));
    }

    [ConformanceTheory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task AProtectedFileNameRoundTripsWithTheSameStorageRulesInSingleAndBatchedInserts(int batchSize)
    {
        var trace = new RecordingTrace();
        var factory = Factory(batchSize: batchSize, trace: trace);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var write = System(factory))
            ids = await SeedAsync(write, Content(128));

        var inserts = trace.Entries.Where(entry => entry.Id == SpoTraceEvent.CommandFinish
            && entry.Command is { Operation: SpoTraceOperation.Insert, Entity: var entity }
            && entity == typeof(SpoFile).FullName).ToArray();
        Assert.NotEmpty(inserts);
        Assert.Equal(batchSize > 1, inserts.Any(static entry => entry.Rows is > 1));

        Assert.Equal("BLOB", Db.ColumnType("spo_file", "spo_protected_name"));
        using var read = System(factory);
        foreach (var (id, name) in new[] { (ids.Passport, "passport.txt"), (ids.Scan, "scan.txt"), (ids.Contract, "contract.txt") })
        {
            var stored = Db.Rows($"SELECT \"FileName\", \"spo_protected_name\" FROM \"spo_file\" WHERE \"Id\" = {Db.GuidLiteral(id)}").Single();
            Assert.Equal(string.Empty, stored[0]);
            var ciphertext = Assert.IsType<byte[]>(stored[1]);
            Assert.NotEmpty(ciphertext);
            Assert.DoesNotContain(name, Encoding.UTF8.GetString(ciphertext), StringComparison.Ordinal);
            Assert.Equal(name, (await read.GetObjectByKeyAsync<SpoFile>(id))!.FileName);
        }

        Assert.Equal("open.txt", (await read.GetObjectByKeyAsync<SpoFile>(ids.Open))!.FileName);
    }

    [ConformanceFact]
    public async Task ProtectedNamesAreStoredOnlyAsCiphertextAndCanBeRenamed()
    {
        var content = Content(3000);
        var model = Model(PfcStores.Base);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var space = Space(model))
            ids = await SeedAsync(space, content);
        using (var space = Space(model))
        {
            var protectedFile = space.GetObjectByKey<SpoFile>(ids.Passport)!;
            Assert.Equal("passport.txt", protectedFile.FileName);
            Assert.Equal("open.txt", space.GetObjectByKey<SpoFile>(ids.Open)!.FileName);
            protectedFile.FileName = Marker + ".txt";
            await space.CommitChangesAsync();
        }

        var name = Db.Rows($"SELECT \"FileName\", \"spo_protected_name\" FROM \"spo_file\" WHERE \"Id\" = {Db.GuidLiteral(ids.Passport)}").Single();
        Assert.Equal(string.Empty, name[0]);
        Assert.False(HoldsMarker(Assert.IsType<byte[]>(name[1])));
        using var read = Space(Model(PfcStores.Base));
        Assert.Equal(Marker + ".txt", read.GetObjectByKey<SpoFile>(ids.Passport)!.FileName);
        await Assert.ThrowsAsync<SpoQueryNotSupportedException>(() =>
            read.Query<SpoFile>().Where(file => file.FileName == Marker + ".txt").ToListAsync());
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Base, PfcStores.Disk)]
    [InlineData(PfcStores.Disk, PfcStores.App)]
    [InlineData(PfcStores.App, PfcStores.Base)]
    public async Task AMovedFileKeepsItsStoredBytesAndStaysReadable(PfcStores from, PfcStores to)
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var space = Space(Model(from)))
            ids = await SeedAsync(space, content);
        var stored = Stored(from, ids.Scan);

        var factory = Factory(from);
        using (var system = System(factory))
        {
            var report = await system.Files.MoveFilesAsync(from, to);
            Assert.Empty(report.Errors);
            Assert.Equal(4, report.Moved);
        }

        Assert.Equal(stored, Stored(to, ids.Scan));
        using var read = Space(Model(from));
        foreach (var id in new[] { ids.Passport, ids.Scan, ids.Contract, ids.Open })
        {
            var file = read.GetObjectByKey<SpoFile>(id)!;
            Assert.Equal(to.ToString(), file.Store);
            Assert.Equal(content, await ReadAllAsync(file.OpenReadAsync()));
            await file.VerifyAsync();
        }
    }

    [ConformanceFact]
    public async Task AnErasedFileIsMovedAsItIsAndAChangedOneIsNot()
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var space = Space(Model(PfcStores.App)))
            ids = await SeedAsync(space, content);
        var factory = Factory(PfcStores.App);
        using (var system = System(factory))
            await system.PersonalData.DestroySubjectKeyAsync(system.GetObjectByKey<PfcPerson>(ids.Person)!, Reason);
        var erased = app.Content[Loc(ids.Passport)];
        app.Content[Loc(ids.Contract)][Header + 5] ^= 1;

        using (var system = System(factory))
        {
            var report = await system.Files.MoveFilesAsync(PfcStores.App, PfcStores.Disk);
            Assert.Equal(3, report.Moved);
            Assert.Equal(ids.Contract.ToString("D") + ": SPO1316", Assert.Single(report.Errors));
        }
        Assert.Equal(erased, Stored(PfcStores.Disk, ids.Passport));
    }

    [ConformanceFact]
    public async Task TwoTenantsHaveTheirOwnKeysAndAContentCopiedToTheOtherTenantFails()
    {
        var content = Content(3000);
        Guid a;
        Guid b;
        using (var space = Space(Model(PfcStores.App), TenantA))
            a = (await SeedAsync(space, content)).Contract;
        using (var space = Space(Model(PfcStores.App), TenantB))
            b = (await SeedAsync(space, content)).Contract;
        Assert.NotEqual(app.Content[Loc(a)][1..17], app.Content[Loc(b)][1..17]);

        using (var read = Space(Model(PfcStores.App), TenantB))
            Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(b)!.OpenReadAsync()));
        app.Content[Loc(b)] = app.Content[Loc(a)];
        using (var read = Space(Model(PfcStores.App), TenantB))
            await Assert.ThrowsAnyAsync<Exception>(() => ReadAllAsync(read.GetObjectByKey<SpoFile>(b)!.OpenReadAsync()));
    }

    [ConformanceTheory]
    [InlineData(PfcStores.Base)]
    [InlineData(PfcStores.Disk)]
    [InlineData(PfcStores.App)]
    public async Task ACopyToAnotherOwnerUsesThatOwnersKeyAndSurvivesErasureOfTheSource(PfcStores store)
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var seed = Space(Model(store)))
            ids = await SeedAsync(seed, content);

        Guid copied;
        using (var source = Space(Model(store)))
        using (var target = Space(Model(store)))
        {
            var other = target.CreateObject<PfcPerson>();
            other.Name = "Bea";
            other.Passport = await source.GetObjectByKey<SpoFile>(ids.Passport)!.CopyAsync(target);
            await target.CommitChangesAsync();
            copied = other.Passport.Id;
        }
        Assert.False(HoldsMarker(Stored(store, copied)));
        Assert.NotEqual(Stored(store, ids.Passport)[1..17], Stored(store, copied)[1..17]);
        using (var system = System(Factory(store)))
            await system.PersonalData.EraseSubjectAsync<PfcPerson>(new SpoKeyValue(ids.Person), Reason);

        using var read = Space(Model(store));
        var file = read.GetObjectByKey<SpoFile>(copied)!;
        Assert.Equal("passport.txt", file.FileName);
        Assert.Equal(content, await ReadAllAsync(file.OpenReadAsync()));
        await Assert.ThrowsAsync<SpoContentErasedException>(() => read.GetObjectByKey<SpoFile>(ids.Passport)!.OpenReadAsync());
    }

    [ConformanceFact]
    public async Task CloneCopiesProtectedContentOnlyOnRequestAndEncryptsItForTheNewSubject()
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var seed = Space(Model(PfcStores.App)))
            ids = await SeedAsync(seed, content);

        Guid copyId;
        using (var space = Space(Model(PfcStores.App)))
        {
            var person = Assert.IsType<PfcPerson>(await space.GetObjectByKeyAsync<PfcPerson>(ids.Person));
            var sourceCase = Assert.IsType<PfcCase>(await space.GetObjectByKeyAsync<PfcCase>(ids.Case));
            var defaultCopy = await space.CloneAsync(sourceCase);
            Assert.Null(defaultCopy.Scan);
            Assert.Null(defaultCopy.Contract);
            var plain = Assert.IsType<SpoFile>(defaultCopy.Open);
            Assert.NotEqual(ids.Open, plain.Id);

            var clone = await space.CloneAsync(person, new SpoCloneOptions { IncludeProtected = true });
            var copy = Assert.IsType<SpoFile>(clone.Passport);
            copyId = copy.Id;
            Assert.NotEqual(ids.Passport, copyId);
            await space.CommitChangesAsync();
            Assert.Equal(clone.Id.ToString("D"), copy.OwnerId);
            Assert.Equal(content, app.Content[Loc(plain.Id)]);
        }

        Assert.False(HoldsMarker(app.Content[Loc(copyId)]));
        Assert.False(app.Content[Loc(ids.Passport)].AsSpan(1, 16).SequenceEqual(app.Content[Loc(copyId)].AsSpan(1, 16)));
        using var read = Space(Model(PfcStores.App));
        var stored = Assert.IsType<SpoFile>(await read.GetObjectByKeyAsync<SpoFile>(copyId));
        Assert.Equal(content, await ReadAllAsync(stored.OpenReadAsync()));
    }

    [ConformanceFact]
    public async Task CloneRefusesAStoredProtectedFileAssignedToAnotherOwnersPlainProperty()
    {
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var seed = Space(Model(PfcStores.App)))
            ids = await SeedAsync(seed, Content(3000));

        using var space = Space(Model(PfcStores.App));
        var source = Assert.IsType<PfcCase>(await space.GetObjectByKeyAsync<PfcCase>(ids.Case));
        var passport = Assert.IsType<SpoFile>(await space.GetObjectByKeyAsync<SpoFile>(ids.Passport));
        source.Open = passport;
        var created = 0;
        space.ObjectsChanged += (_, args) =>
        {
            if (args.Kind == SpoObjectsChangeKind.Created)
                created += args.Objects.Count;
        };

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CloneAsync(source));

        Assert.Equal(SpoObjectSpaceException.FileAlreadyOwned, error.Code);
        Assert.Same(passport, source.Open);
        Assert.Equal(0, created);
    }

    [ConformanceFact]
    public async Task AFileWithoutItsSubjectIsRefusedWhenASubjectIsRequired()
    {
        using var space = Space(Model(PfcStores.App));
        var @case = space.CreateObject<PfcCase>();
        @case.Scan = await SpoFile.FromStreamAsync(space, new MemoryStream(Content(100)), "scan.txt");

        var refused = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());
        Assert.Equal(SpoObjectSpaceException.SubjectMissing, refused.Code);
        Assert.Empty(app.Content);
    }
}
