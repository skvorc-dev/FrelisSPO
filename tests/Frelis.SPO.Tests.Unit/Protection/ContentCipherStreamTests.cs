using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Protection;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Protection;

/// <summary>
/// Chunked file encryption (card P1.F16.2b, D-93). The golden vectors were computed outside this code base (Python, <c>cryptography</c>) from
/// the construction of <see cref="ContentFormat"/>; a change to one of them is a change of the stored format and needs a new version.
/// </summary>
public sealed class ContentCipherStreamTests
{
    private const int Chunk = ContentFormat.MinimumChunkSize;

    private static readonly byte[] KeyBytes = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    private static readonly Guid KeyId = new("0190f7c2-1111-7abc-8def-0123456789ab");
    private static readonly Guid Tenant = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Company = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private static readonly Guid File = new("0190f7c2-3333-7abc-8def-0123456789ab");
    private static readonly Guid OtherFile = new("0190f7c2-4444-7abc-8def-0123456789ab");

    private static UnwrappedKey Key() => UnwrappedKey.Live(KeyId, KeyKind.Person, [.. KeyBytes]);

    private static byte[] Plain(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)((i * 7) + 3))];

    // The salt of the vectors is 20..3f and the nonce prefix a0..a7.
    private static void Fixed(Span<byte> destination)
    {
        var first = destination.Length == ContentFormat.SaltLength ? 0x20 : 0xa0;
        for (var i = 0; i < destination.Length; i++)
            destination[i] = (byte)(first + i);
    }

    private static byte[] Encrypt(byte[] plain, Guid file, int chunk = Chunk, bool fixedRandom = false, int piece = int.MaxValue)
    {
        using var key = Key();
        var target = new MemoryStream();
        using (var writer = ContentCipherStream.ForWriting(target, key, Tenant, Company, file, leaveOpen: true, chunk, fixedRandom ? Fixed : null))
        {
            for (var offset = 0; offset < plain.Length; offset += piece)
                writer.Write(plain, offset, Math.Min(piece, plain.Length - offset));
            writer.Complete();
        }
        return target.ToArray();
    }

    private static ContentCipherStream Reader(Stream stored, Guid? file = null, int max = ContentFormat.DefaultChunkSize, UnwrappedKey? key = null) =>
        ContentCipherStream.ForReading(stored, key ?? Key(), Tenant, Company, file ?? File, leaveOpen: true, max);

    private static byte[] ReadAll(byte[] stored, Guid? file = null)
    {
        using var reader = Reader(new MemoryStream(stored), file);
        var result = new MemoryStream();
        reader.CopyTo(result);
        return result.ToArray();
    }

    // Each chunk is a unit of Chunk + 16 bytes after the header; the last one is shorter or equal.
    private static List<byte[]> Units(byte[] stored)
    {
        var units = new List<byte[]>();
        var unit = Chunk + ContentFormat.TagLength;
        for (var at = ContentFormat.HeaderLength; at < stored.Length; at += unit)
            units.Add(stored[at..Math.Min(stored.Length, at + unit)]);
        return units;
    }

    private static byte[] Join(byte[] stored, IEnumerable<byte[]> units) => [.. stored[..ContentFormat.HeaderLength], .. units.SelectMany(u => u)];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(Chunk - 1)]
    [InlineData(Chunk)]
    [InlineData(Chunk + 1)]
    [InlineData(2 * Chunk)]
    [InlineData((2 * Chunk) + 1)]
    public void ContentOfEverySizeRoundTrips(int length)
    {
        var plain = Plain(length);
        var stored = Encrypt(plain, File);
        Assert.Equal(plain, ReadAll(stored));
        var chunks = Math.Max(1, (length + Chunk - 1) / Chunk);
        Assert.Equal(ContentFormat.HeaderLength + length + (chunks * ContentFormat.TagLength), stored.Length);
    }

    [Fact]
    public async Task TheAsyncFormsAndOddPieceSizesGiveTheSameContent()
    {
        var plain = Plain((3 * Chunk) + 17);
        using var key = Key();
        var target = new MemoryStream();
        await using (var writer = ContentCipherStream.ForWriting(target, key, Tenant, Company, File, leaveOpen: true, Chunk))
        {
            for (var offset = 0; offset < plain.Length; offset += 333)
                await writer.WriteAsync(plain.AsMemory(offset, Math.Min(333, plain.Length - offset)));
            await writer.CompleteAsync();
        }
        await using var reader = Reader(new MemoryStream(target.ToArray()));
        var result = new MemoryStream();
        var buffer = new byte[777];
        int read;
        while ((read = await reader.ReadAsync(buffer)) > 0)
            result.Write(buffer, 0, read);
        Assert.Equal(plain, result.ToArray());
        Assert.Equal(Encrypt(plain, File, piece: 5000).Length, target.Length);
    }

    [Fact]
    public void ADefaultChunkRoundTripsAndEveryChunkHasAFreshNonce()
    {
        var plain = Plain(ContentFormat.DefaultChunkSize + 1);
        var stored = Encrypt(plain, File, ContentFormat.DefaultChunkSize);
        Assert.Equal(plain, ReadAll(stored));
        // Two encryptions of the same content share nothing: salt and prefix are random per file.
        Assert.NotEqual(stored[..ContentFormat.HeaderLength], Encrypt(plain, File, ContentFormat.DefaultChunkSize)[..ContentFormat.HeaderLength]);
    }

    [Fact]
    public void ABytePerReadInnerStreamIsNotTakenForTheEnd()
    {
        var plain = Plain((2 * Chunk) + 9);
        var stored = Encrypt(plain, File);
        using var reader = Reader(new OneByteStream(stored));
        var result = new MemoryStream();
        reader.CopyTo(result);
        Assert.Equal(plain, result.ToArray());
    }

    [Fact]
    public void TheGoldenTwoChunkFileHasExactlyTheCommittedBytes()
    {
        var stored = Encrypt(Plain(Chunk + 5), File, fixedRandom: true);
        Assert.Equal(1122, stored.Length);
        Assert.Equal(
            "010190f7c211117abc8def0123456789ab202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3fa0a1a2a3a4a5a6a700000400",
            Convert.ToHexStringLower(stored[..ContentFormat.HeaderLength]));
        Assert.Equal("de9568b0ede60d2dfd34262968db39c6", Convert.ToHexStringLower(stored.AsSpan(ContentFormat.HeaderLength, 16)));
        Assert.Equal("614875293b116c884eb5adaaa65abe62482defe54e", Convert.ToHexStringLower(stored.AsSpan(stored.Length - 21)));
        Assert.Equal("2975864b68586f25585db320d530dcd7ef1c50f3fa79ea200aab69ef35f336de", Convert.ToHexStringLower(SHA256.HashData(stored)));
        Assert.Equal(Plain(Chunk + 5), ReadAll(stored));
    }

    [Fact]
    public void TheGoldenEmptyFileIsAHeaderAndOneEmptyLastChunk()
    {
        var stored = Encrypt([], File, fixedRandom: true);
        Assert.Equal(
            "010190f7c211117abc8def0123456789ab202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3fa0a1a2a3a4a5a6a700000400155bd7c361b047b2a42b3ea56699e5e0",
            Convert.ToHexStringLower(stored));
        Assert.Empty(ReadAll(stored));
    }

    [Fact]
    public void TheContentKeyIsTheCommittedDerivation()
    {
        var derived = new byte[32];
        ContentFormat.DeriveContentKey(KeyBytes, [.. Enumerable.Range(0x20, 32).Select(i => (byte)i)], Tenant, Company, File, derived);
        Assert.Equal("d9468319e7cade4a3dc6763eb7870a5d5f31a2eb21bdf3b92ebb046311737300", Convert.ToHexStringLower(derived));
    }

    [Fact]
    public void StoredBytesHoldNoPlainMarker()
    {
        var marker = Encoding.ASCII.GetBytes("PLAIN-MARKER-0123456789");
        var plain = new byte[3 * Chunk];
        for (var at = 0; at + marker.Length < plain.Length; at += 97)
            marker.CopyTo(plain, at);
        var stored = Encrypt(plain, File);
        Assert.False(stored.AsSpan().IndexOf(marker) >= 0);
        Assert.False(stored.AsSpan().IndexOf(KeyBytes) >= 0);
    }

    [Fact]
    public void AFileCutAtAChunkBoundaryFailsAfterTheEarlierChunks()
    {
        var stored = Encrypt(Plain((3 * Chunk) + 10), File);
        var units = Units(stored);
        // The chunk now last was written as a middle one, so it does not open as the last.
        var cut = Join(stored, units.Take(2));
        AssertFailsAfter(cut, 1 * Chunk);
        AssertFails(Join(stored, units.Take(1)));
        // The last chunk alone, with the others dropped, is also refused: its index is wrong.
        AssertFails(Join(stored, units.Skip(3)));
    }

    [Fact]
    public void AFileCutInsideAChunkOrAfterTheHeaderOnlyFails()
    {
        var stored = Encrypt(Plain((2 * Chunk) + 10), File);
        AssertFails(stored[..^1]);
        AssertFails(stored[..(ContentFormat.HeaderLength + 100)]);
        AssertFails(stored[..ContentFormat.HeaderLength]);
        AssertFails(stored[..(ContentFormat.HeaderLength + 15)]);
        AssertFails(stored[..(ContentFormat.HeaderLength - 1)]);
        AssertFails([]);
    }

    [Fact]
    public void ReorderedDuplicatedAndDroppedChunksFail()
    {
        var stored = Encrypt(Plain((4 * Chunk) + 10), File);
        var units = Units(stored);
        AssertFails(Join(stored, [units[1], units[0], units[2], units[3], units[4]]));
        AssertFails(Join(stored, [units[0], units[1], units[1], units[2], units[3], units[4]]));
        AssertFails(Join(stored, [units[0], units[2], units[3], units[4]]));
        AssertFails(Join(stored, [units[0], units[1], units[2], units[3], units[4], units[4]]));
        AssertFails(Join(stored, [units[0], units[1], units[2], units[3], units[3], units[4]]));
    }

    [Fact]
    public void AChunkFromAnotherFileOrAnotherWriteOfTheSameFileFails()
    {
        var plain = Plain((3 * Chunk) + 10);
        var stored = Encrypt(plain, File, fixedRandom: true);
        var units = Units(stored);
        // The same key, salt and prefix but another file id: a different content key, and the id is bound.
        var foreign = Units(Encrypt(plain, OtherFile, fixedRandom: true));
        AssertFails(Join(stored, [units[0], foreign[1], units[2], units[3]]));
        AssertFails(Encrypt(plain, OtherFile, fixedRandom: true));
        // The same file written twice with fixed random bytes has the same units; with random bytes the salt differs.
        var again = Encrypt(plain, File);
        AssertFails(Join(stored, [units[0], Units(again)[1], units[2], units[3]]));
        // The header of another write in front of these chunks.
        AssertFails([.. again[..ContentFormat.HeaderLength], .. stored[ContentFormat.HeaderLength..]]);
    }

    [Fact]
    public void OneFlippedBitAnywhereFails()
    {
        var stored = Encrypt(Plain((2 * Chunk) + 10), File);
        for (var position = 0; position < stored.Length; position += 37)
        {
            var damaged = (byte[])stored.Clone();
            damaged[position] ^= 0x01;
            AssertFails(damaged);
        }
        // Every header field and every byte of the last tag.
        for (var position = 0; position < ContentFormat.HeaderLength; position++)
        {
            var damaged = (byte[])stored.Clone();
            damaged[position] ^= 0x80;
            AssertFails(damaged);
        }
        for (var position = stored.Length - 16; position < stored.Length; position++)
        {
            var damaged = (byte[])stored.Clone();
            damaged[position] ^= 0x01;
            AssertFails(damaged);
        }
    }

    [Fact]
    public void BytesAfterTheLastChunkFail()
    {
        AssertFails([.. Encrypt(Plain(Chunk + 10), File), 0x00]);
        AssertFails([.. Encrypt(Plain(2 * Chunk), File), 0x00]);
        var full = Encrypt(Plain(2 * Chunk), File);
        AssertFails([.. full, .. Units(full)[0]]);
    }

    [Fact]
    public void AnEmptyLastChunkAfterFullChunksIsNotACanonicalEncoding()
    {
        var stored = Encrypt(Plain(Chunk), File);
        // Build the other encoding of the same content by hand: a full chunk written as not last, then an empty last chunk.
        var header = stored[..ContentFormat.HeaderLength];
        var contentKey = new byte[32];
        ContentFormat.DeriveContentKey(KeyBytes, ContentFormat.Salt(header), Tenant, Company, File, contentKey);
        using var aes = new AesGcm(contentKey, 16);
        var parts = new List<byte>(header);
        var plain = Plain(Chunk);
        for (uint index = 0; index < 2; index++)
        {
            var last = index == 1;
            var data = new byte[ContentFormat.AssociatedDataLength];
            ContentFormat.AssociatedData(header, index, last, data);
            var nonce = new byte[12];
            ContentFormat.Nonce(header, index, nonce);
            var content = last ? [] : plain;
            var cipher = new byte[content.Length];
            var tag = new byte[16];
            aes.Encrypt(nonce, content, cipher, tag, data);
            parts.AddRange(cipher);
            parts.AddRange(tag);
        }
        AssertFails([.. parts]);
    }

    [Fact]
    public void AForgedChunkSizeIsRefusedWithoutBuffersOfThatSize()
    {
        var stored = Encrypt(Plain(Chunk + 1), File);
        foreach (var size in new uint[] { 0, 1, Chunk - 1, ContentFormat.DefaultChunkSize + 1, int.MaxValue, uint.MaxValue })
        {
            var forged = (byte[])stored.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(forged.AsSpan(ContentFormat.HeaderLength - 4), size);
            AssertFails(forged);
        }
        // A reader's limit is its own: a header that is valid but above it is refused.
        var big = Encrypt(Plain(10), File, ContentFormat.DefaultChunkSize);
        using var reader = Reader(new MemoryStream(big), max: Chunk);
        Assert.Throws<SpoCiphertextInvalidException>(() => reader.ReadByte());
    }

    [Fact]
    public void AnUnknownVersionOrAnotherKeyIdOrAnotherKeyFails()
    {
        var stored = Encrypt(Plain(10), File);
        var version = (byte[])stored.Clone();
        version[0] = 2;
        AssertFails(version);
        using var otherId = UnwrappedKey.Live(Guid.CreateVersion7(), KeyKind.Person, [.. KeyBytes]);
        using (var reader = Reader(new MemoryStream(stored), key: otherId))
            Assert.Throws<SpoCiphertextInvalidException>(() => reader.ReadByte());
        using var otherKey = UnwrappedKey.Live(KeyId, KeyKind.Person, [.. KeyBytes.Select(b => (byte)(b ^ 0xff))]);
        using (var reader = Reader(new MemoryStream(stored), key: otherKey))
            Assert.Throws<SpoCiphertextInvalidException>(() => reader.ReadByte());
    }

    [Fact]
    public void NoPlainByteOfAFailingChunkReachesTheReader()
    {
        var marker = (byte)0xAB;
        var plain = new byte[(2 * Chunk) + 50];
        Array.Fill(plain, (byte)0x11, 0, Chunk);
        Array.Fill(plain, marker, Chunk, plain.Length - Chunk);
        var stored = Encrypt(plain, File);
        stored[ContentFormat.HeaderLength + Chunk + ContentFormat.TagLength + 5] ^= 0x01;
        using var reader = Reader(new MemoryStream(stored));
        var buffer = new byte[plain.Length];
        var got = 0;
        var failed = false;
        try
        {
            int read;
            while ((read = reader.Read(buffer, got, buffer.Length - got)) > 0)
                got += read;
        }
        catch (SpoCiphertextInvalidException)
        {
            failed = true;
        }
        Assert.True(failed);
        Assert.Equal(Chunk, got);
        Assert.DoesNotContain(marker, buffer);
        // A failed stream stays failed and gives nothing.
        Assert.Throws<SpoCiphertextInvalidException>(() => reader.ReadByte());
    }

    [Fact]
    public void AWriterDisposedWithoutCompleteLeavesAFileThatCannotBeRead()
    {
        using var key = Key();
        var target = new MemoryStream();
        using (var writer = ContentCipherStream.ForWriting(target, key, Tenant, Company, File, leaveOpen: true, Chunk))
            writer.Write(Plain((2 * Chunk) + 3));
        AssertFails(target.ToArray());
    }

    [Fact]
    public void ADestroyedKeyIsTheErasedErrorBeforeAnythingIsRead()
    {
        var stored = Encrypt(Plain(10), File);
        using var destroyed = UnwrappedKey.Destroyed(KeyId, KeyKind.Person);
        var inner = new CountingStream(new MemoryStream(stored));
        var error = Assert.Throws<SpoContentErasedException>(() => Reader(inner, key: destroyed));
        Assert.Equal((SpoContentErasedException.ErrorCode, File), (error.Code, error.FileId));
        Assert.Equal(0, inner.BytesRead);
        Assert.IsNotType<SpoCiphertextInvalidException>(error);
        Assert.Throws<SpoContentErasedException>(() =>
            ContentCipherStream.ForWriting(new MemoryStream(), destroyed, Tenant, Company, File));
    }

    [Fact]
    public async Task TheTransformCopiesContentUnderTheNewOwnersKey()
    {
        var plain = Plain((2 * Chunk) + 1);
        using var source = Key();
        using var other = UnwrappedKey.Live(Guid.CreateVersion7(), KeyKind.Person, [.. KeyBytes.Select(b => (byte)(b + 1))]);
        var from = new ContentCipherTransform(source, Tenant, Company, File);
        var to = new ContentCipherTransform(other, Tenant, Company, OtherFile);
        var stored = Encrypt(plain, File);
        var copy = new MemoryStream();
        await from.CopyToAsync(new MemoryStream(stored), to, copy, default);
        Assert.NotEqual(stored[..ContentFormat.HeaderLength], copy.ToArray()[..ContentFormat.HeaderLength]);
        await using (var reader = to.OpenRead(new MemoryStream(copy.ToArray())))
        {
            var result = new MemoryStream();
            await reader.CopyToAsync(result);
            Assert.Equal(plain, result.ToArray());
        }
        // The old key does not open the copy.
        Assert.Throws<SpoCiphertextInvalidException>(() => ReadAll(copy.ToArray(), File));
    }

    [Fact]
    public void NoKeyOrContentByteIsInAnErrorOrItsText()
    {
        var plain = Encoding.ASCII.GetBytes(new string('M', Chunk) + "CONTENT-MARKER");
        var stored = Encrypt(plain, File);
        stored[^20] ^= 1;
        var error = Assert.Throws<SpoCiphertextInvalidException>(() => ReadAll(stored));
        var text = error.ToString();
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("CONTENT-MARKER", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexStringLower(KeyBytes), text, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(KeyBytes), text, StringComparison.Ordinal);
        var erased = Assert.Throws<SpoContentErasedException>(() => Reader(new MemoryStream(), key: UnwrappedKey.Destroyed(KeyId, KeyKind.Person)));
        Assert.DoesNotContain(Convert.ToHexStringLower(KeyBytes), erased.ToString(), StringComparison.Ordinal);
        Assert.Contains(File.ToString(), erased.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ContentOf100MegabytesStreamsInBoundedMemory()
    {
        const long size = 100L * 1024 * 1024;
        var path = Path.Combine(Path.GetTempPath(), "spo-content-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var key = Key();
            var before = GC.GetAllocatedBytesForCurrentThread();
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var writer = ContentCipherStream.ForWriting(file, key, Tenant, Company, File))
            {
                var block = new byte[64 * 1024];
                for (long done = 0; done < size; done += block.Length)
                {
                    Pattern(block, done);
                    writer.Write(block);
                }
                writer.Complete();
            }
            long total = 0;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read))
            using (var reader = ContentCipherStream.ForReading(file, key, Tenant, Company, File))
            {
                var buffer = new byte[64 * 1024];
                var expected = new byte[buffer.Length];
                int read;
                while ((read = reader.Read(buffer)) > 0)
                {
                    Pattern(expected, total);
                    Assert.True(buffer.AsSpan(0, read).SequenceEqual(expected.AsSpan(0, read)));
                    total += read;
                }
            }
            Assert.Equal(size, total);
            // Two chunk buffers per stream plus small buffers; nothing near the size of the file.
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16L * 1024 * 1024);
            Assert.Equal(size + (size / ContentFormat.DefaultChunkSize * ContentFormat.TagLength) + ContentFormat.HeaderLength,
                new FileInfo(path).Length);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    private static void Pattern(byte[] block, long start)
    {
        for (var i = 0; i < block.Length; i++)
            block[i] = (byte)((start + i) * 31 >> 3);
    }

    private static void AssertFails(byte[] stored)
    {
        using var reader = Reader(new MemoryStream(stored));
        var sink = new MemoryStream();
        Assert.Throws<SpoCiphertextInvalidException>(() => reader.CopyTo(sink));
    }

    // Fails, but only after the bytes of the earlier, valid chunks were released.
    private static void AssertFailsAfter(byte[] stored, int released)
    {
        using var reader = Reader(new MemoryStream(stored));
        var sink = new MemoryStream();
        Assert.Throws<SpoCiphertextInvalidException>(() => reader.CopyTo(sink));
        Assert.Equal(released, sink.Length);
    }

    private sealed class OneByteStream(byte[] data) : Stream
    {
        private int position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0 || position >= data.Length)
                return 0;
            buffer[offset] = data[position++];
            return 1;
        }
    }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }
    }
}
