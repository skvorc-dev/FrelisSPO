using System.Buffers;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;

namespace Frelis.SPO.Core.Files;

/// <summary>What the caller says about content that is staged.</summary>
/// <param name="FileName">The name; only its extension is looked at, and it never becomes part of a path.</param>
/// <param name="MimeType">The type the caller gives, or null.</param>
/// <param name="Image">Whether the content must be an image.</param>
internal readonly record struct FileDescription(string FileName, string? MimeType = null, bool Image = false);

/// <summary>Where content waits: small content in memory, larger content in a temp file under <c>root/modelPrefix</c>.</summary>
internal sealed record FileStagingOptions(string Root, string ModelPrefix = "", int MemoryThreshold = 80 * 1024);

/// <summary>
/// The one pipeline content goes through before it is stored (D-90, card P1.F5d.2): read once, counted and hashed while it is read, then
/// typed by its bytes and checked against the limits. It can run on a client and again on a server; a client's answer is advisory.
/// </summary>
/// <remarks>
/// A temp file is opened once, for its owner only, and has no name anybody can use: on Unix it is unlinked at once, on Windows it is opened
/// to be deleted on close. The operating system removes it also when the process dies. No image is decoded and nothing is decompressed.
/// </remarks>
internal static class FileStaging
{
    private const int BufferSize = 80 * 1024;

    /// <summary>How the name of a temp file ends, in the moment it has one.</summary>
    internal const string Suffix = ".staged";

    public static StagedContent Stage(Stream input, FileDescription description, FileLimits limits, FileStagingOptions options,
        CancellationToken cancellationToken = default) =>
        // Safe: with async false nothing is awaited that is not already complete.
        StageCoreAsync(false, input, description, limits, options, cancellationToken).GetAwaiter().GetResult();

    public static Task<StagedContent> StageAsync(Stream input, FileDescription description, FileLimits limits, FileStagingOptions options,
        CancellationToken cancellationToken) =>
        StageCoreAsync(true, input, description, limits, options, cancellationToken);

    private static async Task<StagedContent> StageCoreAsync(bool async, Stream input, FileDescription description, FileLimits limits,
        FileStagingOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Root);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        Stream held = new MemoryStream();
        var kept = false;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            // One byte behind the limit is enough to know the content is too large; nothing more of it is read.
            var most = limits.MaxSize is { } max && max < long.MaxValue ? max + 1 : long.MaxValue;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var wanted = (int)Math.Min(BufferSize, most - size);
                var read = async ? await input.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false) : input.Read(buffer, 0, wanted);
                if (read == 0)
                    break;
                size += read;
                if (limits.MaxSize is { } limit && size > limit)
                    throw FileErrors.Rejected(SpoFileRejection.TooLarge, limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
                hash.AppendData(buffer, 0, read);
                if (held is MemoryStream memory && size > options.MemoryThreshold)
                {
                    var file = TempFile(options, async);
                    held = file;
                    memory.Position = 0;
                    memory.CopyTo(file);
                    memory.Dispose();
                }
                if (async)
                    await held.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                else
                    held.Write(buffer, 0, read);
            }
            if (async)
                await held.FlushAsync(cancellationToken).ConfigureAwait(false);
            else
                held.Flush();
            var staged = Check(held, hash.GetHashAndReset(), description, limits);
            kept = true;
            return staged;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (!kept)
                held.Dispose();
        }
    }

    /// <summary>The type of staged encrypted content: its bytes say nothing about what the plain content is.</summary>
    internal const string SealedType = "application/octet-stream";

    /// <summary>
    /// The content of <paramref name="plain"/> as <paramref name="transform"/> encrypts it (card P1.F5d.11), held like staged content: in memory when
    /// small, else in a temp file nobody can name. Its size and hash are those of the encrypted bytes, which a store checks what it took against.
    /// </summary>
    /// <remarks>Nothing of the plain content is written outside the cipher stream; its type is <see cref="SealedType"/> and it has no pixels.</remarks>
    public static async ValueTask<StagedContent> SealAsync(bool async, StagedContent plain, Protection.ContentCipherTransform transform, FileStagingOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plain);
        using var source = plain.View();
        return await SealAsync(async, source, plain.Size, transform, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Seals a stream of known length without staging its plaintext, for re-encryption of existing content.</summary>
    internal static async ValueTask<StagedContent> SealAsync(bool async, Stream source, long size,
        Protection.ContentCipherTransform transform, FileStagingOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentNullException.ThrowIfNull(options);
        var length = Protection.ContentFormat.StoredLength(size);
        Stream held = length > options.MemoryThreshold ? TempFile(options, async) : new MemoryStream();
        var kept = false;
        try
        {
            using (var writer = transform.OpenWrite(held, leaveOpen: true))
            {
                if (async)
                {
                    await source.CopyToAsync(writer, BufferSize, cancellationToken).ConfigureAwait(false);
                    await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    source.CopyTo(writer, BufferSize);
                    writer.Complete();
                }
            }
            if (async)
                await held.FlushAsync(cancellationToken).ConfigureAwait(false);
            else
                held.Flush();
            // One content has one encoding: any other length is a fault here, never content to store.
            if (held.Length != length)
                throw new InvalidOperationException("Encrypted content does not have the length its format gives.");
            held.Position = 0;
            var sha256 = async ? await SHA256.HashDataAsync(held, cancellationToken).ConfigureAwait(false) : SHA256.HashData(held);
            var staged = new StagedContent(held, sha256, SealedType, null);
            kept = true;
            return staged;
        }
        finally
        {
            if (!kept)
                held.Dispose();
        }
    }

    private static StagedContent Check(Stream held, byte[] sha256, FileDescription description, FileLimits limits)
    {
        var type = ContentSniffer.Detect(held);
        if (description.Image && !ContentSniffer.IsImage(type))
            throw FileErrors.Rejected(SpoFileRejection.NotAnImage, type);
        if (!ContentSniffer.NameFits(description.FileName ?? string.Empty, type) || (description.MimeType is { } given && !ContentSniffer.TypeFits(given, type)))
            throw FileErrors.Rejected(SpoFileRejection.TypeMismatch, type);
        if (!limits.Allows(type))
            throw FileErrors.Rejected(SpoFileRejection.TypeNotAllowed, type);
        (long Width, long Height)? image = null;
        if (ContentSniffer.IsImage(type))
        {
            image = ImageHeaderReader.Read(held, type);
            // Division, so the product of two large sides cannot overflow.
            if (image is { } found && (found.Width > limits.MaxPixels / found.Height || found.Width > int.MaxValue || found.Height > int.MaxValue))
                throw FileErrors.Rejected(SpoFileRejection.TooManyPixels, limits.MaxPixels.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (image is null && description.Image)
                throw FileErrors.Rejected(SpoFileRejection.MalformedImage, type);
        }
        return new StagedContent(held, sha256, type, image);
    }

    private static FileStream TempFile(FileStagingOptions options, bool async)
    {
        // The prefix is the model's, never a user's; it is checked all the same, because it becomes a folder name.
        if (!options.ModelPrefix.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw new ArgumentException("A staging prefix holds letters, digits, '_' and '-' only.", nameof(options));
        var folder = Path.Combine(options.Root, options.ModelPrefix);
        var open = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.Delete,
            Options = async ? FileOptions.Asynchronous : FileOptions.None,
        };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            open.Options |= FileOptions.DeleteOnClose;
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            open.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        var path = Path.Combine(folder, SpoGuid.NewVersion7().ToString("N") + Suffix);
        var file = new FileStream(path, open);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                // The handle keeps the content; without a name it goes with the process, however that ends.
                File.Delete(path);
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }
        return file;
    }
}
