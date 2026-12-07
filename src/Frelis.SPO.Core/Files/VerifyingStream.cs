using System.Buffers;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;

namespace Frelis.SPO.Core.Files;

/// <summary>Counts and hashes content as it is read once, from its start (D-90, card P1.F5d.3).</summary>
/// <remarks>It cannot seek, so no byte is counted twice.</remarks>
internal sealed class VerifyingStream : Stream
{
    private readonly Stream inner;
    private readonly (long Size, byte[] Sha256, string Store)? expected;
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long count;
    private bool judged;

    /// <summary>Counts what is read of <paramref name="inner"/>, which stays the caller's.</summary>
    public VerifyingStream(Stream inner) => this.inner = inner;

    /// <summary>Checks while reading: the read that finds the end, or goes beyond the size, fails when the content differs. Owns <paramref name="inner"/>.</summary>
    public VerifyingStream(Stream inner, long size, byte[] sha256, string store)
    {
        this.inner = inner;
        expected = (size, sha256, store);
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => count; set => throw new NotSupportedException(); }

    /// <summary>Whether exactly <paramref name="size"/> bytes with this hash were read; asked once, at the end.</summary>
    public bool Matches(long size, ReadOnlySpan<byte> sha256) => count == size && hash.GetHashAndReset().AsSpan().SequenceEqual(sha256);

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var read = inner.Read(buffer);
        Take(buffer[..read], buffer.Length);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Take(buffer.Span[..read], buffer.Length);
        return read;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            hash.Dispose();
            if (expected is not null)
                inner.Dispose();
        }
        base.Dispose(disposing);
    }

    private void Take(ReadOnlySpan<byte> bytes, int wanted)
    {
        if (judged)
        {
            if (!bytes.IsEmpty)
                throw FileErrors.Store(SpoFileStoreException.ContentMismatch, expected!.Value.Store); // Safe: only a checking stream judges
            return;
        }
        hash.AppendData(bytes);
        count += bytes.Length;
        if (expected is { } told && (count > told.Size || (bytes.IsEmpty && wanted > 0)))
        {
            judged = true;
            if (!Matches(told.Size, told.Sha256))
                throw FileErrors.Store(SpoFileStoreException.ContentMismatch, told.Store);
        }
    }

    /// <summary>Writes content to a store, checks that the store read all of it and gives it back unchanged, and deletes what fails the check.</summary>
    public static async ValueTask WriteCheckedAsync(bool async, FileStoreEntry store, Guid id, StagedContent content, CancellationToken cancellationToken)
    {
        var sync = async ? null : Synchronous(store);
        var matches = false;
        try
        {
            using (var checking = new VerifyingStream(content.Read()))
            {
                if (sync is null)
                    await store.Store.WriteAsync(id, checking, content.Size, content.Sha256, cancellationToken).ConfigureAwait(false);
                else
                    sync.Write(id, checking, content.Size, content.Sha256);
                matches = checking.Matches(content.Size, content.Sha256);
            }
            matches = matches && await HoldsAsync(async, store, id, content.Size, content.Sha256, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Not the caller's token: what is wrong must not stay because the caller gave up.
            if (!matches)
                await DeleteQuietlyAsync(async, store, id).ConfigureAwait(false);
        }
        if (!matches)
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, store.Name);
    }

    /// <summary>Removes content that must not stay; a store that fails here leaves an orphan, and the first error is the one that counts.</summary>
    public static async ValueTask DeleteQuietlyAsync(bool async, FileStoreEntry store, Guid id)
    {
        try
        {
            if (!async && store.Store is ISpoSyncFileStore sync)
                sync.Delete(id);
            else
                await store.Store.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    /// <summary>The store's synchronous form; a store without one refuses a synchronous call.</summary>
    public static ISpoSyncFileStore Synchronous(FileStoreEntry store) =>
        store.Store as ISpoSyncFileStore ?? throw FileErrors.Store(SpoFileStoreException.NoSynchronousForm, store.Name);

    public static async ValueTask<Stream> OpenAsync(bool async, FileStoreEntry store, Guid id, CancellationToken cancellationToken) =>
        async ? await store.Store.OpenReadAsync(id, cancellationToken).ConfigureAwait(false) : Synchronous(store).OpenRead(id);

    /// <summary>Whether what the store gives back for <paramref name="id"/> has this length and hash; read in pieces.</summary>
    public static async ValueTask<bool> HoldsAsync(bool async, FileStoreEntry store, Guid id, long size, byte[] sha256, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(80 * 1024);
        try
        {
            using var stored = await OpenAsync(async, store, id, cancellationToken).ConfigureAwait(false);
            using var checking = new VerifyingStream(stored);
            // One byte behind the size is enough to know the copy is too long.
            while (checking.Position <= size
                && (async ? await checking.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) : checking.Read(buffer)) > 0)
            {
            }
            return checking.Matches(size, sha256);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
