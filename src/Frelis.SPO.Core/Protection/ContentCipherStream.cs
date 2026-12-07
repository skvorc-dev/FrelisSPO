using System.Buffers;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Exceptions;

namespace Frelis.SPO.Core.Protection;

/// <summary>
/// Encrypts or decrypts file content in chunks (D-93, card P1.F16.2b): AES-256-GCM per chunk, the layout of <see cref="ContentFormat"/>.
/// A writing stream writes the header and the chunks to the inner stream; a reading stream reads them and hands out plain bytes.
/// </summary>
/// <remarks>
/// <para><b>Reading.</b> The plain bytes of a chunk are released only after its tag verified; a damaged, reordered, repeated, foreign or
/// cut-off chunk, a changed header, or bytes after the last chunk fail with <see cref="SpoCiphertextInvalidException"/> (SPO1316) and the
/// stream stays failed. A chunk is checked when it is reached, so a file cut at a chunk boundary yields its earlier chunks and then the
/// error: <b>the content is complete only when a read reached the end without an exception</b>. A caller that needs the whole content
/// before it uses any of it reads to the end first. Memory use is about two chunks, however large the file is.</para>
/// <para><b>Writing.</b> A writer finishes the file only on <see cref="Complete"/> or <see cref="CompleteAsync"/>, which writes the last
/// chunk. A writer that is disposed without it, because the caller failed, leaves a file that cannot be read: it is never mistaken for a
/// complete one. A file of 0 bytes is a header and one empty last chunk.</para>
/// <para>The stream does not seek. It holds a copy of the content key and zeroes it, its buffers and the plain bytes on dispose. It runs on a
/// server only; <see cref="AesGcm"/> does not exist in a browser. Errors and messages never hold key or content bytes.</para>
/// </remarks>
internal sealed class ContentCipherStream : Stream
{
    private readonly Stream inner;
    private readonly bool leaveOpen;
    private readonly bool writing;
    private readonly Guid tenantId;
    private readonly Guid companyId;
    private readonly Guid fileId;
    private readonly Guid keyId;
    private readonly byte[] key;
    private readonly int limitChunkSize;
    private readonly ValueCodec.RandomFill random;
    private readonly byte[] header = new byte[ContentFormat.HeaderLength];
    private readonly string entity;
    private readonly string property;

    private AesGcm? cipher;
    private byte[]? plain;     // writing: the chunk being filled; reading: the chunk released to the caller
    private byte[]? wire;      // writing: the encrypted chunk; reading: the chunk as read, plus one byte of lookahead
    private int chunkSize;
    private int plainPos;
    private int plainLength;
    private uint index;
    private bool headerDone;
    private bool finished;
    private bool faulted;
    private bool disposed;
    private int carry;
    private byte carryByte;

    private ContentCipherStream(Stream inner, bool writing, UnwrappedKey key, Guid tenantId, Guid companyId, Guid fileId, bool leaveOpen, int chunkSize,
        ValueCodec.RandomFill? random, string entity, string property)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(entity);
        ArgumentException.ThrowIfNullOrWhiteSpace(property);
        if (key.IsDestroyed)
            throw new SpoContentErasedException(fileId);
        if (key.Key.Length != ValueCodec.KeyLength)
            throw new ArgumentException("A content key has 32 bytes.", nameof(key));
        this.inner = inner;
        this.writing = writing;
        this.key = (byte[])key.Key.Clone();
        keyId = key.Id;
        this.tenantId = tenantId;
        this.companyId = companyId;
        this.fileId = fileId;
        this.leaveOpen = leaveOpen;
        limitChunkSize = chunkSize;
        this.chunkSize = chunkSize;
        this.random = random ?? RandomNumberGenerator.Fill;
        this.entity = entity;
        this.property = property;
    }

    /// <summary>A stream that encrypts what is written to it into <paramref name="inner"/>.</summary>
    /// <param name="inner">The stream the header and the chunks go to.</param>
    /// <param name="key">The person or privacy key; its id goes into the header.</param>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="companyId">The company, or <see cref="Guid.Empty"/> for content that belongs to none.</param>
    /// <param name="fileId">The id of the file; the content is bound to it.</param>
    /// <param name="leaveOpen">Whether disposing leaves <paramref name="inner"/> open.</param>
    /// <param name="chunkSize">The plain size of a chunk, <see cref="ContentFormat.MinimumChunkSize"/> to <see cref="ContentFormat.MaximumChunkSize"/>.</param>
    /// <param name="random">A source of salts and nonce prefixes, for test vectors.</param>
    /// <exception cref="SpoContentErasedException">The key is destroyed.</exception>
    public static ContentCipherStream ForWriting(Stream inner, UnwrappedKey key, Guid tenantId, Guid companyId, Guid fileId, bool leaveOpen = false,
        int chunkSize = ContentFormat.DefaultChunkSize, ValueCodec.RandomFill? random = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, ContentFormat.MinimumChunkSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(chunkSize, ContentFormat.MaximumChunkSize);
        if (!inner.CanWrite)
            throw new ArgumentException("The stream must be writable.", nameof(inner));
        return new ContentCipherStream(inner, true, key, tenantId, companyId, fileId, leaveOpen, chunkSize, random, "SpoFile", "Content");
    }

    /// <summary>A stream that decrypts what <paramref name="inner"/> holds; nothing is read from it before the first read of the stream.</summary>
    /// <param name="inner">The stream the header and the chunks come from.</param>
    /// <param name="key">The key the header names (its id is compared), or a destroyed one.</param>
    /// <param name="tenantId">The tenant, or <see cref="Guid.Empty"/> without tenant mode.</param>
    /// <param name="companyId">The company, or <see cref="Guid.Empty"/>.</param>
    /// <param name="fileId">The id of the file the content belongs to.</param>
    /// <param name="leaveOpen">Whether disposing leaves <paramref name="inner"/> open.</param>
    /// <param name="maximumChunkSize">The largest chunk size a header may name; a forged header cannot force a larger buffer.</param>
    /// <param name="entity">The entity name errors give.</param>
    /// <param name="property">The property name errors give.</param>
    /// <exception cref="SpoContentErasedException">The key is destroyed (SPO1422); nothing is read from <paramref name="inner"/>.</exception>
    public static ContentCipherStream ForReading(Stream inner, UnwrappedKey key, Guid tenantId, Guid companyId, Guid fileId, bool leaveOpen = false,
        int maximumChunkSize = ContentFormat.DefaultChunkSize, string entity = "SpoFile", string property = "Content")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumChunkSize, ContentFormat.MinimumChunkSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumChunkSize, ContentFormat.MaximumChunkSize);
        if (!inner.CanRead)
            throw new ArgumentException("The stream must be readable.", nameof(inner));
        return new ContentCipherStream(inner, false, key, tenantId, companyId, fileId, leaveOpen, maximumChunkSize, null, entity, property);
    }

    public override bool CanRead => !writing && !disposed;

    public override bool CanWrite => writing && !disposed;

    public override bool CanSeek => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Flush() => inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    // ---- reading ----

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        RequireMode(false);
        if (buffer.Length == 0)
            return 0;
        while (plainPos == plainLength)
        {
            if (!LoadChunkAsync(false, default).GetAwaiter().GetResult())
                return 0;
        }
        return Take(buffer);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        RequireMode(false);
        if (buffer.Length == 0)
            return 0;
        while (plainPos == plainLength)
        {
            if (!await LoadChunkAsync(true, cancellationToken))
                return 0;
        }
        return Take(buffer.Span);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    // Hands out plain bytes of the chunk that was verified, and zeroes what was handed out.
    private int Take(Span<byte> destination)
    {
        var count = Math.Min(destination.Length, plainLength - plainPos);
        var source = plain.AsSpan(plainPos, count);
        source.CopyTo(destination);
        CryptographicOperations.ZeroMemory(source);
        plainPos += count;
        return count;
    }

    // Loads and verifies the next chunk; false at the end of the content.
    private async ValueTask<bool> LoadChunkAsync(bool async, CancellationToken cancellationToken)
    {
        if (faulted)
            throw Invalid();
        if (finished)
            return false;
        var ok = false;
        try
        {
            if (!headerDone)
                await ReadHeaderAsync(async, cancellationToken);
            var unit = chunkSize + ContentFormat.TagLength;
            var buffer = wire!;
            var have = carry;
            if (have == 1)
                buffer[0] = carryByte;
            carry = 0;
            // Filled completely unless the stream ended: a short read of the inner stream is not the end.
            var total = have + await FillAsync(async, buffer, have, unit + 1 - have, cancellationToken);
            bool last;
            int length;
            if (total == unit + 1)
            {
                // One byte more than a chunk: this chunk is not the last, and the byte starts the next.
                last = false;
                length = unit;
                carryByte = buffer[unit];
                carry = 1;
            }
            else
            {
                last = true;
                length = total;
            }
            if (length < ContentFormat.TagLength || (last && length == ContentFormat.TagLength && index != 0) || (!last && index == uint.MaxValue))
                throw Invalid();
            Decrypt(buffer, length, last);
            index++;
            plainPos = 0;
            finished = last;
            ok = true;
            return true;
        }
        finally
        {
            if (!ok)
            {
                faulted = true;
                plainPos = plainLength = 0;
            }
        }
    }

    private async ValueTask ReadHeaderAsync(bool async, CancellationToken cancellationToken)
    {
        var read = await FillAsync(async, header, 0, header.Length, cancellationToken);
        if (read != header.Length || !ContentFormat.TryReadHeader(header, keyId, limitChunkSize, out chunkSize))
            throw Invalid();
        Span<byte> contentKey = stackalloc byte[ValueCodec.KeyLength];
        try
        {
            ContentFormat.DeriveContentKey(key, ContentFormat.Salt(header), tenantId, companyId, fileId, contentKey);
            cipher = new AesGcm(contentKey, ContentFormat.TagLength);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(contentKey);
        }
        plain = ArrayPool<byte>.Shared.Rent(chunkSize);
        wire = ArrayPool<byte>.Shared.Rent(chunkSize + ContentFormat.TagLength + 1);
        headerDone = true;
    }

    private void Decrypt(byte[] buffer, int length, bool last)
    {
        Span<byte> nonce = stackalloc byte[ContentFormat.NonceLength];
        Span<byte> data = stackalloc byte[ContentFormat.AssociatedDataLength];
        ContentFormat.Nonce(header, index, nonce);
        ContentFormat.AssociatedData(header, index, last, data);
        var count = length - ContentFormat.TagLength;
        try
        {
            // The output is the private buffer; the caller sees it only after this returned.
            cipher!.Decrypt(nonce, buffer.AsSpan(0, count), buffer.AsSpan(count, ContentFormat.TagLength), plain.AsSpan(0, count), data);
        }
        // The reasons are not told apart, and the framework's exception is not passed on.
        catch (AuthenticationTagMismatchException)
        {
            CryptographicOperations.ZeroMemory(plain.AsSpan(0, count));
            throw Invalid();
        }
        plainLength = count;
    }

    private async ValueTask<int> FillAsync(bool async, byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        async
            ? await inner.ReadAtLeastAsync(buffer.AsMemory(offset, count), count, throwOnEndOfStream: false, cancellationToken)
            : inner.ReadAtLeast(buffer.AsSpan(offset, count), count, throwOnEndOfStream: false);

    private SpoCiphertextInvalidException Invalid() => new(entity, property);

    // ---- writing ----

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        RequireMode(true);
        while (!buffer.IsEmpty)
        {
            if (plainLength == chunkSize)
                EmitAsync(false, last: false, default).GetAwaiter().GetResult();
            buffer = buffer[Put(buffer)..];
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        RequireMode(true);
        while (!buffer.IsEmpty)
        {
            if (plainLength == chunkSize)
                await EmitAsync(true, last: false, cancellationToken);
            buffer = buffer[Put(buffer.Span)..];
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>Writes the last chunk. Call it once, after the last byte of the content.</summary>
    public void Complete() => CompleteCoreAsync(false, default).GetAwaiter().GetResult();

    /// <inheritdoc cref="Complete"/>
    public ValueTask CompleteAsync(CancellationToken cancellationToken = default) => CompleteCoreAsync(true, cancellationToken);

    // A full chunk is emitted only when more content follows it, so the last chunk is known when Complete is called.
    private int Put(ReadOnlySpan<byte> source)
    {
        var count = Math.Min(source.Length, chunkSize - plainLength);
        source[..count].CopyTo(plain.AsSpan(plainLength));
        plainLength += count;
        return count;
    }

    private async ValueTask CompleteCoreAsync(bool async, CancellationToken cancellationToken)
    {
        RequireMode(true);
        if (finished)
            throw new InvalidOperationException("The content is already complete.");
        await EmitAsync(async, last: true, cancellationToken);
        finished = true;
    }

    private void EnsureWriter()
    {
        if (headerDone)
            return;
        Span<byte> salt = stackalloc byte[ContentFormat.SaltLength];
        Span<byte> prefix = stackalloc byte[ContentFormat.NoncePrefixLength];
        Span<byte> contentKey = stackalloc byte[ValueCodec.KeyLength];
        try
        {
            random(salt);
            random(prefix);
            ContentFormat.WriteHeader(header, keyId, salt, prefix, chunkSize);
            ContentFormat.DeriveContentKey(key, salt, tenantId, companyId, fileId, contentKey);
            cipher = new AesGcm(contentKey, ContentFormat.TagLength);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(contentKey);
        }
        headerDone = true;
    }

    private async ValueTask EmitAsync(bool async, bool last, CancellationToken cancellationToken)
    {
        var ok = false;
        try
        {
            var first = !headerDone;
            EnsureWriter();
            if (first)
            {
                if (async)
                    await inner.WriteAsync(header, cancellationToken);
                else
                    inner.Write(header);
            }
            if (!last && index == uint.MaxValue)
                throw new InvalidOperationException("The content has more chunks than the format can number.");
            var count = plainLength;
            Span<byte> nonce = stackalloc byte[ContentFormat.NonceLength];
            Span<byte> data = stackalloc byte[ContentFormat.AssociatedDataLength];
            ContentFormat.Nonce(header, index, nonce);
            ContentFormat.AssociatedData(header, index, last, data);
            cipher!.Encrypt(nonce, plain.AsSpan(0, count), wire.AsSpan(0, count), wire.AsSpan(count, ContentFormat.TagLength), data);
            if (async)
                await inner.WriteAsync(wire.AsMemory(0, count + ContentFormat.TagLength), cancellationToken);
            else
                inner.Write(wire.AsSpan(0, count + ContentFormat.TagLength));
            index++;
            CryptographicOperations.ZeroMemory(plain.AsSpan(0, count));
            plainLength = 0;
            ok = true;
        }
        finally
        {
            if (!ok)
                faulted = true;
        }
    }

    private void RequireMode(bool forWriting)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (writing != forWriting)
            throw new NotSupportedException();
        if (writing && faulted)
            throw new InvalidOperationException("The stream failed and cannot be used.");
        // A writer allocates its buffers on first use, a reader on its first chunk.
        if (writing && plain is null)
        {
            plain = ArrayPool<byte>.Shared.Rent(chunkSize);
            wire = ArrayPool<byte>.Shared.Rent(chunkSize + ContentFormat.TagLength + 1);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposed)
            return;
        disposed = true;
        if (disposing)
        {
            cipher?.Dispose();
            CryptographicOperations.ZeroMemory(key);
            Return(ref plain);
            Return(ref wire);
            if (!leaveOpen)
                inner.Dispose();
        }
        base.Dispose(disposing);
    }

    private static void Return(ref byte[]? buffer)
    {
        if (buffer is null)
            return;
        ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        buffer = null;
    }
}
