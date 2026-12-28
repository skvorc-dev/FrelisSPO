using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum FcStores { Main, Other }

/// <summary>A test store in memory; it can be told to keep less than it is given.</summary>
public sealed class FcStore : ISpoSyncFileStore
{
    public ConcurrentDictionary<Guid, byte[]> Content { get; } = new();

    public bool Truncates { get; set; }

    public bool RefusesDeletes { get; set; }

    public bool RefusesReads { get; set; }

    public bool InterruptsWrites { get; set; }

    public int Writes { get; private set; }

    /// <summary>When set, the listing gives only what was written before the moment asked for, by this clock.</summary>
    public TimeProvider? Clock { get; set; }

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> written = new();

    public void Write(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256)
    {
        if (InterruptsWrites)
        {
            var partial = new byte[8];
            content.ReadExactly(partial);
            Content[id] = partial;
            throw new IOException("test store interrupted the new copy");
        }
        var copy = new MemoryStream();
        content.CopyTo(copy);
        var bytes = copy.ToArray();
        Writes++;
        written[id] = Clock?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        Content[id] = Truncates ? bytes[..^1] : bytes;
    }

    public Stream OpenRead(Guid id) => RefusesReads
        ? throw new IOException("test store refused a read")
        : new MemoryStream(Content[id], writable: false);

    public void Delete(Guid id)
    {
        if (RefusesDeletes)
            throw new IOException("refused");
        Content.TryRemove(id, out _);
    }

    public Task WriteAsync(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256, CancellationToken cancellationToken)
    {
        Write(id, content, expectedSize, expectedSha256);
        return Task.CompletedTask;
    }

    public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(OpenRead(id));

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        Delete(id);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<Guid> ListAsync(DateTimeOffset olderThan, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (var id in Content.Keys)
            if (Clock is null || written[id] < olderThan)
                yield return id;
    }
}

/// <summary>A file class that always goes to the second store.</summary>
[SpoMapInheritance(SpoInheritance.ParentTable)]
[SpoEntity("7e1c4b20-9d35-4a68-8f12-3c6a0b9d5e11")]
[SpoFileStorage(FcStores.Other)]
[SpoFileLimit("1KB")]
public partial class FcArchived : SpoFile;

/// <summary>An owner whose properties and class name stores and limits.</summary>
[SpoEntity("7e1c4b20-9d35-4a68-8f12-3c6a0b9d5e12")]
[SpoFileStorage(FcStores.Other)]
public partial class FcFolder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("FcFolder-Plain")] public partial SpoFile? Plain { get; set; }

    [SpoField(2), SpoAssociation("FcFolder-Pinned"), SpoFileStorage(FcStores.Main), SpoFileLimit("8", "text/*")] public partial SpoFile? Pinned { get; set; }
}

public sealed class FcModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [FcFolder.SpoMetadata, FcArchived.SpoMetadata];
}

/// <summary>
/// Card P1.F5d.3 (D-90): content goes from a stream into a staged file, the commit writes it to a store and checks the copy, the row keeps
/// the store's name, and the content is read, checked and copied through that name.
/// </summary>
public abstract class FileContentTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly FcStore main = new();
    private readonly FcStore other = new();

    private SpoModel Model(Action<Frelis.SPO.Core.Files.SpoFileStorageBuilder>? configure = null,
        Func<Frelis.SPO.Abstractions.Providers.ISpoProvider>? provider = null, RecordingTrace? trace = null)
    {
        var builder = new SpoModelBuilder().AddModule<FoModule>()
            .UseFileStorage<FcStores>(configure ?? (f => f.Add(FcStores.Main, main).Add(FcStores.Other, other).Default(FcStores.Main)));
        if (trace is not null)
            builder.UseTrace(trace);
        var model = builder.Build(provider?.Invoke() ?? NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    // Where the content of a stored file lies in its store: under the locator of its row, never under its id (card P1.CR.13).
    private Guid LocatorOf(SpoModel model, Guid id)
    {
        using var space = Open(model);
        return space.GetObjectByKey<FoAttachment>(id)!.StoredContentId;
    }

    private static MemoryStream Bytes(string text) => new(Encoding.UTF8.GetBytes(text));

    private static byte[] Png(byte width, byte height) =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, width, 0, 0, 0, height, 8, 2, 0, 0, 0];

    private static string ReadText(Stream content)
    {
        using var reader = new StreamReader(content);
        return reader.ReadToEnd();
    }

    // A card with one attachment holding the text.
    private async Task<Guid> Saved(SpoModel model, string text, string name = "note.txt")
    {
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, Bytes(text), name, CancellationToken.None);
        file.Card = card;
        await space.CommitChangesAsync();
        return file.Id;
    }

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CloneCopiesAnImageWithItsOwnKeyAndOwner(bool stored, bool async)
    {
        var model = Model();
        using var seed = Open(model);
        var original = seed.CreateObject<FoCard>();
        original.Name = "card";
        var bytes = Png(3, 2);
        using var input = new MemoryStream(bytes);
        var photo = SpoImage.FromStream(seed, input, "photo.png");
        original.Photo = photo;
        if (stored)
            seed.CommitChanges();

        using var reopened = stored ? Open(model) : null;
        var space = reopened ?? seed;
        var source = stored ? Assert.IsType<FoCard>(space.GetObjectByKey<FoCard>(original.Id)) : original;
        var clone = async ? await space.CloneAsync(source) : space.Clone(source);
        var copy = Assert.IsType<SpoImage>(clone.Photo);
        Assert.NotEqual(photo.Id, copy.Id);
        Assert.Equal(("photo.png", "image/png", 3, 2), (copy.FileName, copy.MimeType, copy.Width, copy.Height));
        Assert.False(main.Content.ContainsKey(copy.Id));
        if (async)
            await space.CommitChangesAsync();
        else
            space.CommitChanges();

        Assert.Equal((original.Id.ToString("D"), 2), (source.Photo!.OwnerId, source.Photo.OwnerField));
        Assert.Equal((clone.Id.ToString("D"), 2), (copy.OwnerId, copy.OwnerField));
        Assert.Equal(bytes, main.Content[photo.StoredContentId]);
        Assert.Equal(bytes, main.Content[copy.StoredContentId]);
    }

    [ConformanceFact]
    public async Task CloneDiscardsItsNewObjectsWhenAFileIsCorrupt()
    {
        var model = Model();
        using var space = Open(model);
        var source = space.CreateObject<FoCard>();
        source.Name = "card";
        using var photo = new MemoryStream(Png(3, 2));
        using var cover = new MemoryStream(Png(4, 2));
        source.Photo = SpoImage.FromStream(space, photo, "photo.png");
        source.Cover = SpoImage.FromStream(space, cover, "cover.png");
        space.CommitChanges();
        main.Content[source.Cover.StoredContentId][^1] ^= 1;

        var error = await Assert.ThrowsAsync<SpoFileStoreException>(() => space.CloneAsync(source));

        Assert.Equal(SpoFileStoreException.ContentMismatch, error.Code);
        Assert.False(space.IsModified);
        Assert.Equal(2, main.Content.Count);
        Assert.Single(await space.Query<FoCard>().ToListAsync());
    }

    [ConformanceTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCommitStoresTheContentAndTheRowSaysWhere(bool async)
    {
        var model = Model();
        Guid id;
        using (var space = Open(model))
        {
            var card = space.CreateObject<FoCard>();
            card.Name = "card";
            var image = async
                ? await SpoImage.FromStreamAsync(space, new MemoryStream(Png(3, 2)), "photo.png")
                : SpoImage.FromStream(space, new MemoryStream(Png(3, 2)), "photo.png");
            card.Photo = image;
            Assert.Empty(main.Content); // nothing before the commit
            if (async)
                await space.CommitChangesAsync();
            else
                space.CommitChanges();
            id = image.Id;
        }

        using var read = Open(model);
        var stored = read.GetObjectByKey<SpoImage>(id)!;
        Assert.Equal(("photo.png", "image/png", "Main", (long)Png(3, 2).Length, 3, 2),
            (stored.FileName, stored.MimeType, stored.Store, stored.Size, stored.Width!.Value, stored.Height!.Value));
        Assert.Equal(SHA256.HashData(Png(3, 2)), stored.Sha256);
        Assert.Equal(Png(3, 2), main.Content[stored.StoredContentId]);
        Assert.Empty(other.Content);
        var back = new MemoryStream();
        using (var content = async ? await stored.OpenReadAsync() : stored.OpenRead())
            content.CopyTo(back);
        Assert.Equal(Png(3, 2), back.ToArray());
        if (async)
            await stored.VerifyAsync();
        else
            stored.Verify();
    }

    [ConformanceFact]
    public async Task AStoreThatKeepsLessThanItWasGivenFailsTheCommitAndNothingIsWritten()
    {
        var model = Model();
        main.Truncates = true;
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png(1, 1)), "a.png");

        var error = await Assert.ThrowsAsync<SpoFileStoreException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoFileStoreException.ContentMismatch, error.Code);
        Assert.Empty(main.Content);
        using (var read = Open(model))
            Assert.Empty(read.Query<FoCard>().ToList());
        // The content is still staged: the same commit works once the store does.
        main.Truncates = false;
        await space.CommitChangesAsync();
        Assert.Single(main.Content);
    }

    [ConformanceFact]
    public async Task ACommitThatFailsBehindTheStageOutLeavesTheContentAndTheNextOneDoesNotWriteItAgain()
    {
        var fail = true;
        var model = Model(provider: () => CommitFaultProvider.Wrap(NewProvider(), onWrite: w =>
        {
            if (fail && w.StartsWith("insert FoCard", StringComparison.Ordinal))
                throw new InvalidOperationException("stop");
        }));
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png(1, 1)), "a.png");

        await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());
        Assert.Single(main.Content); // an orphan until the commit succeeds
        fail = false;
        await space.CommitChangesAsync();

        Assert.Equal(1, main.Writes);
        await card.Photo.VerifyAsync();
    }

    [ConformanceFact]
    public async Task ANewFileThatNothingOwnsIsRefusedBeforeAnyContentIsWritten()
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png(1, 1)), "a.png");
        var orphan = await SpoFile.FromStreamAsync(space, Bytes("nobody's"), "b.txt");

        var error = await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync());

        Assert.Equal(SpoObjectSpaceException.FileWithoutOwner, error.Code);
        Assert.Empty(main.Content);
        space.Delete(orphan);
        await space.CommitChangesAsync();
        Assert.Single(main.Content);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContentIsDeletedOnlyBehindTheCommitThatRemovesItsRowAndAFailureThereDoesNotFailIt(bool refused)
    {
        var trace = new RecordingTrace();
        var model = Model(trace: trace);
        var id = await Saved(model, "going");
        main.RefusesDeletes = refused;
        using (var space = Open(model))
        {
            space.Purge(Deleted(space, id));
            Assert.Single(main.Content); // not before the commit
            await space.CommitChangesAsync();
        }

        Assert.Equal(refused ? 1 : 0, main.Content.Count);
        Assert.Equal(refused ? 1 : 0, trace.Entries.Count(static e => e.Id == SpoTraceEvent.FileContentNotDeleted));
        using var read = Open(model);
        Assert.Empty(read.Query<FoAttachment>().IncludeDeleted().ToList());
    }

    private static FoAttachment Deleted(ISpoObjectSpace space, Guid id)
    {
        var file = space.GetObjectByKey<FoAttachment>(id)!;
        space.Delete(file);
        space.CommitChanges();
        return space.Query<FoAttachment>().IncludeDeleted().Single(f => f.Id == id);
    }

    [ConformanceFact]
    public async Task ATamperedCopyIsFoundByVerifyAndByAReadThatChecks()
    {
        var model = Model(f => f.Add(FcStores.Main, main).Default(FcStores.Main).VerifyOnRead());
        var id = await Saved(model, "the content as it was");
        using var space = Open(model);
        var file = space.GetObjectByKey<FoAttachment>(id)!;
        Assert.Equal("the content as it was", ReadText(await file.OpenReadAsync()));

        main.Content[file.StoredContentId][0] ^= 1;

        Assert.Equal(SpoFileStoreException.ContentMismatch, (await Assert.ThrowsAsync<SpoFileStoreException>(() => file.VerifyAsync())).Code);
        var content = await file.OpenReadAsync();
        Assert.Equal(SpoFileStoreException.ContentMismatch, Assert.Throws<SpoFileStoreException>(() => content.CopyTo(Stream.Null)).Code);
    }

    [ConformanceFact]
    public async Task ARenamedStoreMemberOpensOldRowsOnlyUnderTheOldName()
    {
        var id = await Saved(Model(f => f.Add(FcStores.Main, main).Default(FcStores.Main)), "kept");

        // The enum member is now another one; the name the rows keep is given.
        using (var space = Open(Model(f => f.Add(FcStores.Other, main, s => s.Name("Main")).Default(FcStores.Other))))
            Assert.Equal("kept", ReadText(await space.GetObjectByKey<FoAttachment>(id)!.OpenReadAsync()));

        using var without = Open(Model(f => f.Add(FcStores.Other, main).Default(FcStores.Other)));
        var file = without.GetObjectByKey<FoAttachment>(id)!; // the row itself loads
        var error = await Assert.ThrowsAsync<SpoFileStoreException>(() => file.OpenReadAsync());
        Assert.Equal((SpoFileStoreException.UnknownStore, "Main"), (error.Code, error.Store));
    }

    [ConformanceFact]
    public async Task ACopyIsAnIndependentFileWithTheSameContent()
    {
        var model = Model();
        var id = await Saved(model, "copied text");
        Guid copied;
        using (var space = Open(model))
        {
            var source = space.GetObjectByKey<FoAttachment>(id)!;
            var card = space.CreateObject<FoCard>();
            card.Name = "second";
            var copy = await source.CopyAsync(space);
            copy.Card = card;
            await space.CommitChangesAsync();
            copied = copy.Id;
        }

        Assert.NotEqual(id, copied);
        Assert.Equal(main.Content[LocatorOf(model, id)], main.Content[LocatorOf(model, copied)]);
        using var read = Open(model);
        var (one, two) = (read.GetObjectByKey<FoAttachment>(id)!, read.GetObjectByKey<FoAttachment>(copied)!);
        Assert.Equal((one.FileName, one.MimeType, one.Size), (two.FileName, two.MimeType, two.Size));
        Assert.Equal(one.Sha256, two.Sha256);
    }

    [ConformanceFact]
    public async Task LimitsOfTheModelApplyAtTheStreamAndThoseOfAStoreAtTheCommit()
    {
        var model = Model(f => f.MaxSize(100).Add(FcStores.Main, main, s => s.MaxSize(10).AllowedTypes("text/*")).Default(FcStores.Main));
        using var space = Open(model);

        var atStream = await Assert.ThrowsAsync<SpoFileRejectedException>(() => SpoFile.FromStreamAsync(space, Bytes(new string('a', 101)), "a.txt"));
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, Bytes(new string('a', 11)), "a.txt", CancellationToken.None);
        file.Card = card;
        var atCommit = await Assert.ThrowsAsync<SpoFileRejectedException>(() => space.CommitChangesAsync());

        Assert.Equal((SpoFileRejection.TooLarge, SpoFileRejection.TooLarge), (atStream.Reason, atCommit.Reason));
        Assert.Empty(main.Content);
    }

    [ConformanceFact]
    public async Task AModelWithoutAStoreTakesNoContentAndANewFileNeedsSome()
    {
        var without = Model(static _ => { });
        using (var space = Open(without))
        {
            var error = await Assert.ThrowsAsync<SpoFileStoreException>(() => SpoFile.FromStreamAsync(space, Bytes("x"), "a.txt"));
            Assert.Equal(SpoFileStoreException.NoStore, error.Code);
        }

        using var other = Open(Model());
        var card = other.CreateObject<FoCard>();
        card.Name = "card";
        card.Cover = other.CreateObject<SpoImage>();
        (card.Cover.FileName, card.Cover.MimeType) = ("empty.png", "image/png");
        Assert.Equal(SpoObjectSpaceException.FileWithoutContent, (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => other.CommitChangesAsync())).Code);
    }

    [ConformanceFact]
    public async Task AStoredFileCannotBeUpdatedToATypeABrowserRuns()
    {
        var model = Model();
        var id = await Saved(model, "plain words");
        using var space = Open(model);
        var file = space.GetObjectByKey<FoAttachment>(id)!;

        file.MimeType = "text/html";
        var error = await Assert.ThrowsAsync<SpoFileRejectedException>(() => space.CommitChangesAsync());
        space.Rollback();
        file.MimeType = "text/csv"; // another type of plain text is still the application's to name
        await space.CommitChangesAsync();

        Assert.Equal(SpoFileRejection.TypeMismatch, error.Reason);
    }

    [ConformanceFact]
    public async Task TheTypeDetectedAtIntakeIsStoredByTheServerAndClonesAndCopiesFindTheirOwn()
    {
        var model = Model();
        var id = await Saved(model, "plain words");
        Guid photoId, cardId;
        using (var space = Open(model))
        {
            var card = space.CreateObject<FoCard>();
            card.Name = "card";
            cardId = card.Id;
            // The application named a type of the family; the stored detected type is still the bytes' own.
            card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png(3, 2)), "a.png");
            photoId = card.Photo.Id;
            await space.CommitChangesAsync();
            Assert.Equal("image/png", card.Photo.StoredDetectedType);
        }

        using var read = Open(model);
        Assert.Equal("text/plain", read.GetObjectByKey<FoAttachment>(id)!.StoredDetectedType);
        Assert.Equal("image/png", read.GetObjectByKey<SpoImage>(photoId)!.StoredDetectedType);
        var clone = await read.CloneAsync(read.GetObjectByKey<FoCard>(cardId)!);
        await read.CommitChangesAsync();
        Assert.Equal("image/png", clone.Photo!.StoredDetectedType);
    }

    [ConformanceFact]
    public async Task AnUpdateOfTheTypeOfAStoredFileStaysInTheFamilyOfItsContent()
    {
        var model = Model();
        var id = await Saved(model, "plain words");
        using var space = Open(model);
        var file = space.GetObjectByKey<FoAttachment>(id)!;

        foreach (var named in new[] { "application/pdf", "image/png", "application/zip", "text/html", "image/svg+xml", "application/x-anything-but-text" })
        {
            file.MimeType = named;
            var error = await Assert.ThrowsAsync<SpoFileRejectedException>(() => space.CommitChangesAsync());
            Assert.Equal(SpoFileRejection.TypeMismatch, error.Reason);
            space.Rollback();
        }
        file.MimeType = "text/csv";
        await space.CommitChangesAsync();
        file.MimeType = "application/octet-stream";
        await space.CommitChangesAsync();
        file.FileName = "page.html"; // the name is display text and is not checked against the content again
        await space.CommitChangesAsync();

        using var read = Open(model);
        Assert.Equal(("page.html", "application/octet-stream"), (read.GetObjectByKey<FoAttachment>(id)!.FileName, read.GetObjectByKey<FoAttachment>(id)!.MimeType));
    }

    [ConformanceFact]
    public async Task AnImageStaysInItsFamilyWhenItsTypeIsEdited()
    {
        var model = Model();
        Guid photoId;
        using (var space = Open(model))
        {
            var card = space.CreateObject<FoCard>();
            card.Name = "card";
            card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png(3, 2)), "a.png");
            photoId = card.Photo.Id;
            await space.CommitChangesAsync();
        }
        using var edit = Open(model);
        var photo = edit.GetObjectByKey<SpoImage>(photoId)!;

        photo.MimeType = "image/jpeg";
        Assert.Equal(SpoFileRejection.TypeMismatch, (await Assert.ThrowsAsync<SpoFileRejectedException>(() => edit.CommitChangesAsync())).Reason);
        edit.Rollback();
        photo.MimeType = "text/plain";
        Assert.Equal(SpoFileRejection.TypeMismatch, (await Assert.ThrowsAsync<SpoFileRejectedException>(() => edit.CommitChangesAsync())).Reason);
        edit.Rollback();
        photo.MimeType = "IMAGE/PNG; charset=binary";
        await edit.CommitChangesAsync();
    }

    [ConformanceFact]
    public async Task AFileFromBeforeTheDetectedTypeWasStoredStillReadsAndTakesOnlyTheGenericType()
    {
        var model = Model();
        var id = await Saved(model, "plain words");
        Db.Execute("UPDATE \"spo_file\" SET \"spo_detected_type\" = NULL");
        using var space = Open(model);
        var file = space.GetObjectByKey<FoAttachment>(id)!;

        Assert.Null(file.StoredDetectedType);
        using (var content = await file.OpenReadAsync())
            Assert.Equal("plain words", await new StreamReader(content).ReadToEndAsync());
        file.FileName = "renamed.txt"; // everything but the type stays editable
        await space.CommitChangesAsync();
        file.MimeType = "text/csv";
        Assert.Equal(SpoFileRejection.TypeMismatch, (await Assert.ThrowsAsync<SpoFileRejectedException>(() => space.CommitChangesAsync())).Reason);
        space.Rollback();
        file.MimeType = "application/octet-stream";
        await space.CommitChangesAsync();

        using var read = Open(model);
        Assert.Equal(("renamed.txt", "application/octet-stream"), (read.GetObjectByKey<FoAttachment>(id)!.FileName, read.GetObjectByKey<FoAttachment>(id)!.MimeType));
    }

    [ConformanceFact]
    public async Task ANewFileTheApplicationGaveADetectedTypeIsRefused()
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        var file = await SpoFileBase.CreateFromStreamAsync<FoAttachment>(space, Bytes("plain words"), "note.txt", CancellationToken.None);
        file.Card = card;
        file.ForgeDetectedType("application/pdf");

        Assert.Equal(SpoObjectSpaceException.SystemFieldChanged, (await Assert.ThrowsAsync<SpoObjectSpaceException>(() => space.CommitChangesAsync())).Code);
    }

    [ConformanceFact]
    public async Task ANewFileReadsFromItsStagedContentAndRollbackDropsIt()
    {
        var model = Model();
        using var space = Open(model);
        var card = space.CreateObject<FoCard>();
        card.Name = "card";
        card.Photo = await SpoImage.FromStreamAsync(space, new MemoryStream(Png(1, 1)), "a.png");

        var back = new MemoryStream();
        using (var content = await card.Photo.OpenReadAsync())
        {
            Assert.False(content.CanWrite);
            await content.CopyToAsync(back);
        }
        var verify = await Assert.ThrowsAsync<SpoFileStoreException>(() => card.Photo.VerifyAsync());
        space.Rollback();
        await space.CommitChangesAsync();

        Assert.Equal(Png(1, 1), back.ToArray());
        Assert.Equal(SpoFileStoreException.ContentNotStored, verify.Code);
        Assert.Empty(main.Content);
    }

    private SpoModel Declared()
    {
        var model = new SpoModelBuilder().AddModule<FcModule>()
            .UseFileStorage<FcStores>(f => f.MaxSize("1MB").Add(FcStores.Main, main).Add(FcStores.Other, other).Default(FcStores.Main))
            .Build(NewProvider());
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        return model;
    }

    [ConformanceFact]
    public async Task ThePropertyNamesTheStoreBeforeTheClass()
    {
        var model = Declared();
        using var space = Open(model);
        var folder = space.CreateObject<FcFolder>();
        folder.Plain = await SpoFile.FromStreamAsync(space, Bytes("by class"), "a.txt");
        folder.Pinned = await SpoFile.FromStreamAsync(space, Bytes("pinned"), "b.txt");

        await space.CommitChangesAsync();

        Assert.Equal(("Other", "Main"), (folder.Plain.Store, folder.Pinned.Store));
        Assert.Equal([folder.Plain.StoredContentId], other.Content.Keys);
        Assert.Equal([folder.Pinned.StoredContentId], main.Content.Keys);
    }

    // Card P1.CR.19: a commit that failed after the content went to a store outside the database leaves the new file with that attempt's locator;
    // a retry that moves the file to a property stored in the database reads the content under the file's id, so the locator is dropped.
    [ConformanceFact]
    public async Task ARetryThatMovesANewFileToTheDatabaseDropsTheLocatorOfTheFailedAttempt()
    {
        var fail = true;
        var model = new SpoModelBuilder().AddModule<FcModule>()
            .UseFileStorage<FcStores>(f => f.MaxSize("1MB").Add(FcStores.Main, main).AddDatabase(FcStores.Other).Default(FcStores.Main))
            .Build(CommitFaultProvider.Wrap(NewProvider(), onWrite: w =>
            {
                if (fail && w.StartsWith("insert FcFolder", StringComparison.Ordinal))
                    throw new InvalidOperationException("stop");
            }));
        using (var connection = OpenConnection())
            connection.EnsureSchema(model.Schema, SpoSchemaMode.CreateOrCheck);
        Guid id;
        using (var space = Open(model))
        {
            var folder = space.CreateObject<FcFolder>();
            var file = await SpoFile.FromStreamAsync(space, Bytes("moved"), "a.txt");
            folder.Pinned = file; // the store outside the database
            await Assert.ThrowsAnyAsync<Exception>(() => space.CommitChangesAsync());
            fail = false;
            folder.Pinned = null;
            folder.Plain = file; // the class's store: the database
            await space.CommitChangesAsync();
            id = file.Id;
            Assert.Equal(id, file.StoredContentId);
        }

        using var read = Open(model);
        var stored = read.GetObjectByKey<SpoFile>(id)!;
        Assert.Equal("Other", stored.Store);
        Assert.Equal("moved", ReadText(await stored.OpenReadAsync()));
        await stored.VerifyAsync();
    }

    [ConformanceFact]
    public async Task TheLimitsOfAPropertyHoldAtTheCommitAndThoseOfAFileClassAtTheStream()
    {
        var model = Declared();
        using var space = Open(model);

        var atStream = await Assert.ThrowsAsync<SpoFileRejectedException>(
            () => SpoFileBase.CreateFromStreamAsync<FcArchived>(space, Bytes(new string('a', 1025)), "a.txt", CancellationToken.None));
        space.CreateObject<FcFolder>().Pinned = await SpoFile.FromStreamAsync(space, Bytes("nine char"), "b.txt");
        var atCommit = await Assert.ThrowsAsync<SpoFileRejectedException>(() => space.CommitChangesAsync());

        Assert.Equal((SpoFileRejection.TooLarge, SpoFileRejection.TooLarge), (atStream.Reason, atCommit.Reason));
        Assert.Empty(main.Content);
    }

    [ConformanceFact]
    public void ADeclarationThatNamesNoStoreOrWidensALimitIsAnErrorWhenTheModelIsDefined()
    {
        static string Refused(Action<Frelis.SPO.Core.Files.SpoFileStorageBuilder> configure) =>
            Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<FcModule>().UseFileStorage<FcStores>(configure).Define()).Code;

        Assert.Equal(SpoModelException.FileStoreNotRegistered, Refused(f => f.Add(FcStores.Main, main).Default(FcStores.Main)));
        Assert.Equal(SpoModelException.FileLimitWidens, Refused(f => f.MaxSize(100).Add(FcStores.Main, main).Add(FcStores.Other, other).Default(FcStores.Main)));
        Assert.Equal(SpoModelException.FileLimitWidens, Refused(f => f.AllowedTypes("application/pdf").Add(FcStores.Main, main).Add(FcStores.Other, other).Default(FcStores.Main)));
    }

    [ConformanceFact]
    public void AWronglyRegisteredStoreIsAnErrorWhenTheModelIsDefined()
    {
        static string Refused(Action<Frelis.SPO.Core.Files.SpoFileStorageBuilder> configure) =>
            Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<FoModule>().UseFileStorage<FcStores>(configure).Define()).Code;

        Assert.Equal(SpoModelException.FileStoreDefaultMissing, Refused(f => f.Add(FcStores.Main, main)));
        Assert.Equal(SpoModelException.FileStoreNotRegistered, Refused(f => f.Add(FcStores.Main, main).Default(FcStores.Other)));
        Assert.Equal(SpoModelException.FileStoreNameTaken, Refused(f => f.Add(FcStores.Main, main).Add(FcStores.Other, other, s => s.Name("Main")).Default(FcStores.Main)));
        Assert.Throws<ArgumentException>(() => new SpoModelBuilder().UseFileStorage<FcStores>(f => f.Add(FsStores.Database, main)));
    }
}
