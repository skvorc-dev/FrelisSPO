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

    private ISpoObjectSpaceFactory Factory(PfcStores into = PfcStores.Base)
    {
        var factory = Db.CreateFactory(Builder(into).Define(), o =>
        {
            o.UseTenantKeys(roots);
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

    // The bytes a store holds for a file: the pieces in order, the file on disk, or what the application store keeps.
    private byte[] Stored(PfcStores store, Guid id)
    {
        switch (store)
        {
            case PfcStores.App:
                return app.Content[id];
            case PfcStores.Disk:
                return File.ReadAllBytes(Directory.GetFiles(root, id.ToString("N"), SearchOption.AllDirectories).Single());
            default:
                var all = new MemoryStream();
                foreach (var row in Db.Rows($"SELECT \"Data\" FROM \"spo_file_content\" WHERE \"FileId\" = {Db.GuidLiteral(id)} ORDER BY \"Seq\""))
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
                app.Content[id] = bytes;
                break;
            case PfcStores.Disk:
                File.WriteAllBytes(Directory.GetFiles(root, id.ToString("N"), SearchOption.AllDirectories).Single(), bytes);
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
        var stored = app.Content[scan];
        app.Content[scan] = change < 0 ? stored[..^-change] : [.. stored, 0x42];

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
        app.Content[scan] = app.Content[scan][..(Header + Chunk + Tag)];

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
        app.Content[ids.Scan] = app.Content[ids.Passport];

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

    [ConformanceFact]
    public async Task AnUnavailableRootKeyIsTheTypedRefusalAndNothingPlainIsGiven()
    {
        var content = Content(3000);
        Guid scan;
        using (var space = Space(Model(PfcStores.App)))
            scan = (await SeedAsync(space, content)).Scan;

        roots.Current = null;
        using var read = Space(Model(PfcStores.App));
        var file = read.GetObjectByKey<SpoFile>(scan)!;
        var refused = await Assert.ThrowsAsync<SpoTenantKeyUnavailableException>(() => file.OpenReadAsync());
        Assert.Equal(TenantA, refused.TenantId);
        Assert.Throws<SpoTenantKeyUnavailableException>(() => file.OpenRead());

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
        // A rotation does not re-encrypt files: the ones on the retired key are left, so it is not complete, and the key check counts them.
        Assert.False(rotated.IsComplete);
        Assert.True(rotated.ValuesNotMoved >= 2);
        var check = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.True(check.Kinds.Single(k => k.Kind == SpoDataKeyKind.Person).ValuesOnRetiredKeys >= 2);
        await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Privacy, Reason);

        // Content written before both rotations reads under the retired key, which the root rotation re-wrapped.
        using (var read = Space(Model(PfcStores.Base)))
        {
            foreach (var id in new[] { before.Passport, before.Scan, before.Contract })
                Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(id)!.OpenReadAsync()));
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
    public async Task TheKeyCheckCountsEncryptedFilesOnEachKeyAndARetiredKeyWithFilesIsNeverUnused(PfcStores store)
    {
        var content = Content(2000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) seeded;
        using (var space = Space(Model(store)))
            seeded = await SeedAsync(space, content);
        var factory = Factory(store);

        var before = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        Assert.True(before.IsClean);
        var person = before.Kinds.Single(k => k.Kind == SpoDataKeyKind.Person);
        var privacy = before.Kinds.Single(k => k.Kind == SpoDataKeyKind.Privacy);
        // The files of the person's two properties are values of the person's key; the confidential one is a value of the privacy key.
        Assert.True(person.ValuesOnActiveKeys >= 2 && person.ValuesOnRetiredKeys == 0);
        Assert.True(privacy.ValuesOnActiveKeys >= 1);

        var rotated = await factory.Keys.RotateDataKeysAsync(TenantA, SpoDataKeyKind.Person, Reason);

        Assert.False(rotated.IsComplete); // the retired key still has files
        var after = await factory.Keys.CheckKeysAsync(TenantA, Reason);
        var retired = after.Kinds.Single(k => k.Kind == SpoDataKeyKind.Person);
        Assert.True(retired.RetiredKeys >= 1);
        Assert.True(retired.ValuesOnRetiredKeys >= 2);
        Assert.True(retired.RowsOnRetiredKeys >= 2);
        using (var read = Space(Model(store)))
            foreach (var id in new[] { seeded.Passport, seeded.Scan })
                Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(id)!.OpenReadAsync()));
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
        var erased = app.Content[ids.Passport];
        app.Content[ids.Contract][Header + 5] ^= 1;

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
        Assert.NotEqual(app.Content[a][1..17], app.Content[b][1..17]);

        using (var read = Space(Model(PfcStores.App), TenantB))
            Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(b)!.OpenReadAsync()));
        app.Content[b] = app.Content[a];
        using (var read = Space(Model(PfcStores.App), TenantB))
            await Assert.ThrowsAnyAsync<Exception>(() => ReadAllAsync(read.GetObjectByKey<SpoFile>(b)!.OpenReadAsync()));
    }

    [ConformanceFact]
    public async Task ACopyToAnotherOwnerIsEncryptedUnderThatOwnersKey()
    {
        var content = Content(3000);
        (Guid Person, Guid Case, Guid Passport, Guid Scan, Guid Contract, Guid Open) ids;
        using (var space = Space(Model(PfcStores.App)))
            ids = await SeedAsync(space, content);

        Guid copied;
        using (var space = Space(Model(PfcStores.App)))
        {
            var other = space.CreateObject<PfcPerson>();
            other.Name = "Bea";
            other.Passport = await space.GetObjectByKey<SpoFile>(ids.Passport)!.CopyAsync(space);
            await space.CommitChangesAsync();
            copied = other.Passport.Id;
        }
        Assert.False(HoldsMarker(app.Content[copied]));
        Assert.NotEqual(app.Content[ids.Passport][1..17], app.Content[copied][1..17]);
        using var read = Space(Model(PfcStores.App));
        Assert.Equal(content, await ReadAllAsync(read.GetObjectByKey<SpoFile>(copied)!.OpenReadAsync()));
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
            Assert.Equal(content, app.Content[plain.Id]);
        }

        Assert.False(HoldsMarker(app.Content[copyId]));
        Assert.False(app.Content[ids.Passport].AsSpan(1, 16).SequenceEqual(app.Content[copyId].AsSpan(1, 16)));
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
