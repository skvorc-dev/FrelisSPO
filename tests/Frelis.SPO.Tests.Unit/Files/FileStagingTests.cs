using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Files;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Files;

/// <summary>Card P1.F5d.2 (D-90): the staging pipeline, the type sniffer, the image header reader and the limits. Fixtures are built in code.</summary>
public sealed class FileStagingTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "spo-staging-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    private FileStagingOptions Options(int threshold = 16) => new(root, "app_", threshold);

    private StagedContent Stage(byte[] content, string name = "file", bool image = false, FileLimits? limits = null, string? mime = null) =>
        FileStaging.Stage(new MemoryStream(content), new FileDescription(name, mime, image), limits ?? FileLimits.Default, Options());

    private SpoFileRejection Rejected(byte[] content, string name = "file", bool image = false, FileLimits? limits = null, string? mime = null) =>
        Assert.Throws<SpoFileRejectedException>(() => Stage(content, name, image, limits, mime)).Reason;

    private static byte[] Join(params byte[][] parts) => [.. parts.SelectMany(static p => p)];

    private static byte[] U16(int value, bool big = false)
    {
        var b = new byte[2];
        if (big)
            BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)value);
        else
            BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)value);
        return b;
    }

    private static byte[] U32(long value, bool big = false)
    {
        var b = new byte[4];
        if (big)
            BinaryPrimitives.WriteUInt32BigEndian(b, (uint)value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)value);
        return b;
    }

    private static byte[] Png(int width, int height) =>
        Join([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], U32(13, true), "IHDR"u8.ToArray(), U32(width, true), U32(height, true), [8, 2, 0, 0, 0]);

    // An application segment, fill bytes, then the frame header.
    private static byte[] Jpeg(int width, int height) =>
        Join([0xFF, 0xD8, 0xFF, 0xE0], U16(4, true), [0, 0], [0xFF, 0xFF, 0xFF, 0xC0], U16(11, true), [8], U16(height, true), U16(width, true), [1, 1, 0x11, 0]);

    private static byte[] Gif(int width, int height) => Join("GIF89a"u8.ToArray(), U16(width), U16(height), [0, 0, 0]);

    private static byte[] Bmp(int width, int height) => Join("BM"u8.ToArray(), new byte[12], U32(40), U32(width), U32(-height & 0xFFFFFFFFL), new byte[28]);

    private static byte[] Webp(string kind, byte[] data) => Join("RIFF"u8.ToArray(), U32(4 + 8 + data.Length), "WEBP"u8.ToArray(), Encoding.ASCII.GetBytes(kind), U32(data.Length), data);

    private static byte[] Tiff(int width, int height, long directory = 8) => Join("II*\0"u8.ToArray(), U32(directory), U16(2),
        U16(256), U16(3), U32(1), U32(width), U16(257), U16(4), U32(1), U32(height), U32(0));

    private static byte[] Zip(params string[] names)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in names)
                using (var entry = zip.CreateEntry(name).Open())
                    entry.Write(new byte[1 << 20]);
        return buffer.ToArray();
    }

    public static TheoryData<string, int, int> Images => new()
    {
        { "png", 30, 20 }, { "jpeg", 31, 21 }, { "gif", 32, 22 }, { "bmp", 33, 23 }, { "vp8", 34, 24 }, { "vp8l", 35, 25 }, { "vp8x", 36, 26 }, { "tiff", 37, 27 },
    };

    private static byte[] Image(string kind, int width, int height) => kind switch
    {
        "png" => Png(width, height),
        "jpeg" => Jpeg(width, height),
        "gif" => Gif(width, height),
        "bmp" => Bmp(width, height),
        "vp8" => Webp("VP8 ", Join([0, 0, 0, 0x9D, 0x01, 0x2A], U16(width), U16(height))),
        "vp8l" => Webp("VP8L", Join([0x2F], U32((uint)(width - 1) | ((long)(uint)(height - 1) << 14)), [0, 0, 0, 0, 0])),
        "vp8x" => Webp("VP8X", Join([0, 0, 0, 0], [.. U32(width - 1).Take(3)], [.. U32(height - 1).Take(3)])),
        _ => Tiff(width, height),
    };

    [Theory]
    [MemberData(nameof(Images))]
    public void AnImageDeclaresItsSize(string kind, int width, int height)
    {
        using var staged = Stage(Image(kind, width, height), image: true);

        Assert.StartsWith("image/", staged.MimeType, StringComparison.Ordinal);
        Assert.Equal((width, height), (staged.Width!.Value, staged.Height!.Value));
    }

    [Fact]
    public void AnImageHeaderThatPointsPastTheEndIsRefusedForAnImageAndHasNoSizeOtherwise()
    {
        var broken = Tiff(10, 10, directory: 100_000);

        Assert.Equal(SpoFileRejection.MalformedImage, Rejected(broken, image: true));
        using var staged = Stage(broken);
        Assert.Null(staged.Width);
    }

    [Theory]
    [InlineData("%PDF-1.7\n", ContentSniffer.Pdf)]
    [InlineData("junk\n%PDF-1.7\n", ContentSniffer.Pdf)]
    [InlineData("a line of text, čćž\n", ContentSniffer.Text)]
    [InlineData("BM is how this note starts", ContentSniffer.Text)]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>", ContentSniffer.Binary)]
    [InlineData("  <!DOCTYPE html><html></html>", ContentSniffer.Binary)]
    [InlineData("hello <script>alert(1)</script>", ContentSniffer.Binary)]
    [InlineData("a\u0000b", ContentSniffer.Binary)]
    [InlineData("", ContentSniffer.Binary)]
    public void TextAndDocumentsAreToldByTheirBytes(string content, string type)
    {
        using var staged = Stage(Encoding.UTF8.GetBytes(content));

        Assert.Equal((type, (long)Encoding.UTF8.GetByteCount(content)), (staged.MimeType, staged.Size));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>")]
    [InlineData("<html></html>")]
    public void MarkupIsNeverAnImage(string content) => Assert.Equal(SpoFileRejection.NotAnImage, Rejected(Encoding.UTF8.GetBytes(content), "a.svg", image: true));

    [Theory]
    [InlineData("word/document.xml", ContentSniffer.Docx)]
    [InlineData("xl/workbook.xml", ContentSniffer.Xlsx)]
    [InlineData("ppt/presentation.xml", ContentSniffer.Pptx)]
    [InlineData("other/data.bin", ContentSniffer.Zip)]
    public void AZipIsToldByTheNamesInItsDirectory(string part, string type)
    {
        using var staged = Stage(Zip("[Content_Types].xml", part));

        Assert.Equal(type, staged.MimeType);
    }

    [Fact]
    public void ZipEntriesAreNeverRead()
    {
        var bomb = Zip("[Content_Types].xml", "word/document.xml", "word/big.bin");
        var counted = new CountingStream(bomb);

        Assert.Equal(ContentSniffer.Docx, ContentSniffer.Detect(counted));

        // The head, the end of the file and the directory records.
        Assert.True(counted.BytesRead <= 4096 + 65_557 + 300, counted.BytesRead.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheLeadingSignatureWins()
    {
        using var staged = Stage(Join(Jpeg(5, 5), Zip("a.txt")), "photo.jpg", image: true);

        Assert.Equal(ContentSniffer.Jpeg, staged.MimeType);
    }

    [Theory]
    [InlineData("photo.jpg", null)]
    [InlineData("photo", "image/jpeg")]
    public void ContentThatDoesNotFitItsNameOrGivenTypeIsRefused(string name, string? mime)
    {
        byte[] executable = [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00];

        Assert.Equal(SpoFileRejection.TypeMismatch, Rejected(executable, name, mime: mime));
        Assert.Equal(SpoFileRejection.TypeMismatch, Rejected(Png(1, 1), "scan.pdf"));
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("image/svg+xml")]
    [InlineData("application/xhtml+xml")]
    [InlineData("text/javascript")]
    public void ContentIsNeverGivenATypeABrowserRuns(string mime)
    {
        Assert.Equal(SpoFileRejection.TypeMismatch, Rejected("<html><script>x</script></html>"u8.ToArray(), "page.bin", mime: mime));
        Assert.Equal(SpoFileRejection.TypeMismatch, Rejected("plain words"u8.ToArray(), "page.txt", mime: mime));
    }

    [Fact]
    public void TheSizeLimitPassesAtTheLimitAndStopsOneByteBehindIt()
    {
        var limits = new FileLimits { MaxSize = 100 };
        using (var staged = Stage(new byte[100], limits: limits))
            Assert.Equal(100, staged.Size);

        var input = new CountingStream(new byte[100_000]);
        var error = Assert.Throws<SpoFileRejectedException>(() => FileStaging.Stage(input, new FileDescription("a"), limits, Options()));

        Assert.Equal((SpoFileRejection.TooLarge, "SPO1603", 101L), (error.Reason, error.Code, input.BytesRead));
    }

    [Fact]
    public void LimitsOnlyGetStricter()
    {
        var limits = new FileLimits { MaxSize = 10, MaxPixels = 100 }.AllowingOnly("image/*").And(new FileLimits { MaxSize = 20 }.AllowingOnly("image/png", "text/plain"));

        Assert.Equal((10L, 100L), (limits.MaxSize!.Value, limits.MaxPixels));
        Assert.True(limits.Allows("image/png"));
        Assert.False(limits.Allows("image/gif"));
        Assert.False(limits.Allows("text/plain"));
        Assert.Equal(SpoFileRejection.TypeNotAllowed, Rejected(Gif(1, 1), limits: FileLimits.Default.AllowingOnly("image/png")));
    }

    [Fact]
    public void ATinyImageThatDeclaresTooManyPixelsIsRefused() => Assert.Equal(SpoFileRejection.TooManyPixels, Rejected(Png(30_000, 30_000), image: true));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContentIsKeptWithItsHashAndLeavesNoNamedFile(bool async)
    {
        var content = RandomNumberGenerator.GetBytes(300_000);
        var input = new CountingStream(content) { Seekable = false };

        using var staged = async
            ? await FileStaging.StageAsync(input, new FileDescription("a"), FileLimits.Default, Options(), CancellationToken.None)
            : FileStaging.Stage(input, new FileDescription("a"), FileLimits.Default, Options());

        Assert.Equal(SHA256.HashData(content), staged.Sha256);
        var back = new MemoryStream();
        staged.Read().CopyTo(back);
        Assert.Equal(content, back.ToArray());
        // Unlinked while it is held (Unix), so a process that dies leaves nothing behind.
        if (!OperatingSystem.IsWindows())
            Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancellationInTheMiddleLeavesNoFile()
    {
        using var cancel = new CancellationTokenSource();
        var input = new CountingStream(new byte[500_000]) { AfterFirstRead = cancel.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileStaging.StageAsync(input, new FileDescription("a"), FileLimits.Default, Options(), cancel.Token));

        Assert.True(!Directory.Exists(root) || !Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void StagingAHundredMegabytesOfTextDoesNotHoldThem()
    {
        var input = new RepeatedStream(100L * 1024 * 1024);
        var before = GC.GetAllocatedBytesForCurrentThread();

        using var staged = FileStaging.Stage(input, new FileDescription("big.txt"), FileLimits.Default, Options(80 * 1024));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((ContentSniffer.Text, 100L * 1024 * 1024), (staged.MimeType, staged.Size));
        Assert.True(allocated < 2 * 1024 * 1024, allocated.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class CountingStream(byte[] content) : MemoryStream(content)
    {
        public long BytesRead { get; private set; }

        public bool Seekable { get; init; } = true;

        public Action? AfterFirstRead { get; init; }

        public override bool CanSeek => Seekable;

        public override int Read(byte[] buffer, int offset, int count) => Count(base.Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = Read(buffer.Span);
            AfterFirstRead?.Invoke();
            return ValueTask.FromResult(read);
        }

        private int Count(int read)
        {
            BytesRead += read;
            return read;
        }
    }

    private sealed class RepeatedStream(long length) : Stream
    {
        private long at;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => at; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, length - at);
            buffer.AsSpan(offset, read).Fill((byte)'a');
            at += read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
