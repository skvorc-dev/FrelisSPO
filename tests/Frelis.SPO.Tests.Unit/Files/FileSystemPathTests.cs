using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Files;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Files;

/// <summary>Card P1.F5d.5a (D-90): the paths of the file-system store, and that a write leaves its content or nothing.</summary>
public sealed class FileSystemPathTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-disk-" + Guid.NewGuid().ToString("N"));
    private readonly string outside = Path.Combine(Path.GetTempPath(), "spo-outside-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        foreach (var folder in new[] { root, outside })
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
    }

    private FileSystemFileStore Store() => new(root, "disk");

    private string[] Files() => Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : [];

    [Fact]
    public void APathIsTheRootTheLastBytesOfTheIdAndTheId()
    {
        var id = new Guid("0197a3b0-1111-7222-8333-444455556789");

        Assert.Equal(Path.Combine(Path.GetFullPath(root), "67", "89", "0197a3b0111172228333444455556789"), Store().PathOf(id));
    }

    [Fact]
    public async Task ContentIsWrittenReadListedAndDeleted()
    {
        var store = Store();
        var id = Guid.CreateVersion7();
        var content = RandomNumberGenerator.GetBytes(300_000);

        await store.WriteAsync(id, new MemoryStream(content), content.Length, SHA256.HashData(content), CancellationToken.None);

        Assert.Equal([store.PathOf(id)], Files());
        var back = new MemoryStream();
        using (var read = store.OpenRead(id))
            read.CopyTo(back);
        Assert.Equal(content, back.ToArray());
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.PathOf(id)));
        Assert.Equal([id], await store.ListAsync(DateTimeOffset.UtcNow.AddMinutes(1), CancellationToken.None).ToListAsync());
        Assert.Empty(await store.ListAsync(DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None).ToListAsync());

        store.Delete(id);
        store.Delete(id); // content that is not there is no error
        Assert.Empty(Files());
        Assert.Equal(SpoFileStoreException.ContentMismatch, Assert.Throws<SpoFileStoreException>(() => store.OpenRead(id)).Code);
    }

    [Fact]
    public async Task ACancelledWriteLeavesTheFolderAsItWas()
    {
        using var cancel = new CancellationTokenSource();
        var content = new CancellingStream(cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().WriteAsync(Guid.CreateVersion7(), content, 1, new byte[32], cancel.Token));

        Assert.Empty(Files());
    }

    [Fact]
    public void AFolderThatLeadsOutOfTheRootIsRefused()
    {
        if (OperatingSystem.IsWindows())
            return; // a link needs a right a test run may not have
        var id = new Guid("0197a3b0-1111-7222-8333-444455556789");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(root, "67"), outside);
        var store = Store();

        Assert.True(store.HasLinkOut());
        var error = Assert.Throws<SpoFileStoreException>(() => store.Write(id, new MemoryStream([1]), 1, new byte[32]));
        Assert.Equal(SpoFileStoreException.UnsafePath, error.Code);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    private enum Stores { Disk }

    [Fact]
    public void AModelRejectsAStoreWithALinkOutsideItsRootAtDefinition()
    {
        if (OperatingSystem.IsWindows())
            return;
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(root, "linked-folder"), outside);
        var builder = new SpoModelBuilder().UseFileStorage<Stores>(files => files.AddFileSystem(Stores.Disk, root).Default(Stores.Disk));

        var failure = Assert.Throws<SpoModelException>(builder.Define);

        Assert.Equal(SpoModelException.FileFolderLinksOut, failure.Code);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void AFileReadRefusesALinkInPlaceOfContent()
    {
        if (OperatingSystem.IsWindows())
            return;
        var id = Guid.CreateVersion7();
        var store = Store();
        var contentPath = store.PathOf(id);
        Directory.CreateDirectory(Path.GetDirectoryName(contentPath)!);
        Directory.CreateDirectory(outside);
        var outsidePath = Path.Combine(outside, "fixture.txt");
        File.WriteAllText(outsidePath, "separate fixture");
        File.CreateSymbolicLink(contentPath, outsidePath);

        var failure = Assert.Throws<SpoFileStoreException>(() => store.OpenRead(id));

        Assert.Equal(SpoFileStoreException.UnsafePath, failure.Code);
        Assert.Equal("separate fixture", File.ReadAllText(outsidePath));
    }

    private sealed class CancellingStream(CancellationTokenSource cancel) : MemoryStream(new byte[500_000])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancel.Cancel();
            return ValueTask.FromResult(buffer.Length);
        }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            await destination.WriteAsync(new byte[1000], CancellationToken.None);
            await cancel.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
