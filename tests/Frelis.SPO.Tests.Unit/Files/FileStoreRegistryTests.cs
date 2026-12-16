using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Files;

/// <summary>Card P1.F5d.3 (D-90): which store a file goes to, the name its row keeps, and the check of what a store took and holds.</summary>
public sealed class FileStoreRegistryTests : IDisposable
{
    private enum Stores { Main, Archive, Other }

    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-stores-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    private static FileStoreRegistry Registry(MemoryStore? main = null, string? archiveName = null) =>
        new([(Stores.Main, null, main ?? new MemoryStore(), null), (Stores.Archive, archiveName, new MemoryStore(), null)], Stores.Main);

    private StagedContent Staged(byte[] content) =>
        FileStaging.Stage(new MemoryStream(content), new FileDescription("a"), FileLimits.Default, new FileStagingOptions(root, "", 16));

    private static string Refused(Action act) => Assert.Throws<SpoModelException>(act).Code;

    [Fact]
    public void ThePropertyWinsOverTheClassAndTheClassOverTheDefault()
    {
        var registry = Registry();

        Assert.Equal("Main", registry.Resolve(null, null).Name);
        Assert.Equal("Archive", registry.Resolve(null, Stores.Archive).Name);
        Assert.Equal("Main", registry.Resolve(Stores.Main, Stores.Archive).Name);
    }

    [Fact]
    public void AValueThatIsNotRegisteredIsAnError()
    {
        Assert.Equal(SpoModelException.FileStoreNotRegistered, Refused(() => Registry().Resolve(Stores.Other, null)));
        Assert.Equal(SpoModelException.FileStoreNotRegistered, Refused(() => new FileStoreRegistry([(Stores.Main, null, new MemoryStore(), null)], Stores.Other)));
        Assert.Equal(SpoModelException.FileStoreDefaultMissing, Refused(() => new FileStoreRegistry([(Stores.Main, null, new MemoryStore(), null)], null)));
    }

    [Fact]
    public void ValuesAndNamesAreRegisteredOnce()
    {
        var store = new MemoryStore();

        Assert.Equal(SpoModelException.FileStoreRegisteredTwice, Refused(() => new FileStoreRegistry([(Stores.Main, "a", store, null), (Stores.Main, "b", store, null)], Stores.Main)));
        Assert.Equal(SpoModelException.FileStoreNameTaken, Refused(() => Registry(archiveName: "Main")));
        Assert.Equal(SpoModelException.FileStoreNameInvalid, Refused(() => Registry(archiveName: " ")));
        Assert.Equal(SpoModelException.FileStoreNameInvalid, Refused(() => Registry(archiveName: new string('a', FileStoreRegistry.MaxNameLength + 1))));
    }

    [Fact]
    public void AFileLimitOnAnOrdinaryAssociationIsRefused()
    {
        var entityId = new EntityId(Guid.CreateVersion7());
        var target = new EntityId(Guid.CreateVersion7());
        var metadata = new EntityMetadata(entityId, "Example.Owner", [])
        {
            Associations =
            [
                new AssociationMetadata("Items", "Owner-Items", AssociationKind.Collection, target, typeof(object), [1], _ => null)
                {
                    FileLimit = new SpoFileLimitMetadata("1MB", 0),
                },
            ],
        };

        var failure = Assert.Throws<SpoModelException>(() => FileDeclarations.Check([metadata], null));

        Assert.Equal(SpoModelException.FileDeclarationMisplaced, failure.Code);
        Assert.Contains("Example.Owner.Items", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnparseableDeclaredSizeCannotDefaultToAnUnlimitedFile()
    {
        var metadata = new EntityMetadata(new EntityId(Guid.CreateVersion7()), "Example.Document", [])
        {
            FileLimits = [new SpoFileLimitMetadata("unrecognized size", 0)],
        };

        var failure = Assert.Throws<SpoModelException>(() => FileDeclarations.Check([metadata], null));

        Assert.Equal(SpoModelException.FileLimitInvalid, failure.Code);
        Assert.Contains("Example.Document", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARowFindsItsStoreByTheNameItKeeps()
    {
        // The member was renamed to Archive; its rows say "cold".
        Assert.Equal(Stores.Archive, Registry(archiveName: "cold").Named("cold").Value);

        var error = Assert.Throws<SpoFileStoreException>(() => Registry().Named("cold"));
        Assert.Equal((SpoFileStoreException.UnknownStore, "cold"), (error.Code, error.Store));
        Assert.Contains("cold", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContentIsWrittenAndCanBeCheckedAgain(bool async)
    {
        var store = new MemoryStore();
        var entry = Registry(store).Resolve(null, null);
        var id = Guid.CreateVersion7();
        var content = RandomNumberGenerator.GetBytes(200_000);
        using var staged = Staged(content);

        await VerifyingStream.WriteCheckedAsync(async, entry, id, staged, CancellationToken.None);

        Assert.Equal(content, store.Content[id]);
        Assert.True(await VerifyingStream.HoldsAsync(async, entry, id, staged.Size, staged.Sha256, CancellationToken.None));
        store.Content[id][1000] ^= 1;
        Assert.False(await VerifyingStream.HoldsAsync(async, entry, id, staged.Size, staged.Sha256, CancellationToken.None));
        store.Content[id] = [.. content, 0];
        Assert.False(await VerifyingStream.HoldsAsync(async, entry, id, staged.Size, staged.Sha256, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStoreThatDoesNotTakeAllOfTheContentFailsTheWriteAndKeepsNothing(bool readsAll)
    {
        // It keeps less than it read, or it reads less than there is.
        var store = new MemoryStore { Keep = 100, ReadsAll = readsAll };
        var entry = Registry(store).Resolve(null, null);
        using var staged = Staged(RandomNumberGenerator.GetBytes(5000));

        var error = await Assert.ThrowsAsync<SpoFileStoreException>(
            async () => await VerifyingStream.WriteCheckedAsync(true, entry, Guid.CreateVersion7(), staged, CancellationToken.None));

        Assert.Equal(SpoFileStoreException.ContentMismatch, error.Code);
        Assert.Empty(store.Content);
    }

    [Fact]
    public async Task ASynchronousWriteNeedsAStoreThatHasOne()
    {
        var entry = new FileStoreRegistry([(Stores.Main, null, new AsyncOnlyStore(), null)], Stores.Main).Resolve(null, null);
        using var staged = Staged([1, 2, 3]);

        var error = await Assert.ThrowsAsync<SpoFileStoreException>(
            async () => await VerifyingStream.WriteCheckedAsync(false, entry, Guid.CreateVersion7(), staged, CancellationToken.None));

        Assert.Equal(SpoFileStoreException.NoSynchronousForm, error.Code);
    }

    private sealed class AsyncOnlyStore : ISpoFileStore
    {
        public Task WriteAsync(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream());

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;

        public IAsyncEnumerable<Guid> ListAsync(DateTimeOffset olderThan, CancellationToken cancellationToken) => AsyncEnumerable.Empty<Guid>();
    }

    private sealed class MemoryStore : ISpoSyncFileStore
    {
        public Dictionary<Guid, byte[]> Content { get; } = [];

        public int? Keep { get; init; }

        public bool ReadsAll { get; init; } = true;

        public void Write(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256) =>
            WriteAsync(id, content, expectedSize, expectedSha256, CancellationToken.None).GetAwaiter().GetResult();

        public Stream OpenRead(Guid id) => new MemoryStream(Content[id]);

        public void Delete(Guid id) => Content.Remove(id);

        public async Task WriteAsync(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256, CancellationToken cancellationToken)
        {
            var copy = new MemoryStream();
            if (ReadsAll)
                await content.CopyToAsync(copy, cancellationToken);
            else
            {
                var first = new byte[Keep!.Value];
                await content.ReadExactlyAsync(first, cancellationToken);
                copy.Write(first);
            }
            Content[id] = Keep is { } kept ? copy.ToArray()[..kept] : copy.ToArray();
        }

        public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream(Content[id]));

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
        {
            Content.Remove(id);
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<Guid> ListAsync(DateTimeOffset olderThan, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            foreach (var id in Content.Keys.ToList())
                yield return id;
        }
    }
}
