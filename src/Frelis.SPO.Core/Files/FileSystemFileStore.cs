using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;

namespace Frelis.SPO.Core.Files;

/// <summary>File content in a folder (D-90, card P1.F5d.5a): one file per content, named by the file's id alone, under two levels of folders.</summary>
/// <remarks>
/// The root is made absolute once. A path is made of the root and the id; no name anybody gave is ever part of it. A write goes to a temp
/// file beside its place, is flushed to disk and renamed over it, so a reader sees the old content, the new one or none. A folder under the
/// root that is a link is refused. Files and folders are created for their owner only (Unix).
/// </remarks>
internal sealed class FileSystemFileStore : ISpoSyncFileStore
{
    private const int BufferSize = 80 * 1024;
    private const string TempSuffix = ".tmp";

    private readonly string name;

    public FileSystemFileStore(string root, string name)
    {
        Root = Canonical(root);
        this.name = name;
    }

    /// <summary>The folder of the store, absolute, without a trailing separator, its own link followed.</summary>
    public string Root { get; }

    public static string Canonical(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var folder = new DirectoryInfo(full);
        return folder.Exists && folder.ResolveLinkTarget(returnFinalTarget: true) is { } target
            ? Path.TrimEndingDirectorySeparator(target.FullName)
            : full;
    }

    /// <summary>Whether a folder of the first two levels under the root is a link that leads out of the root.</summary>
    public bool HasLinkOut()
    {
        if (!Directory.Exists(Root))
            return false;
        foreach (var first in new DirectoryInfo(Root).EnumerateDirectories())
        {
            if (LeadsOut(first))
                return true;
            if (first.LinkTarget is null && first.EnumerateDirectories().Any(LeadsOut))
                return true;
        }
        return false;
    }

    private bool LeadsOut(DirectoryInfo folder) =>
        folder.LinkTarget is not null && (folder.ResolveLinkTarget(returnFinalTarget: true) is not { } target || !Within(Root, target.FullName));

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or lies below it.</summary>
    public static bool Within(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(root, comparison) || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>Where the content of <paramref name="id"/> lies. The folders come from the id's last bytes, which differ where ids made one after another share their first.</summary>
    internal string PathOf(Guid id)
    {
        var hex = id.ToString("N");
        var path = Path.Combine(Root, hex[28..30], hex[30..32], hex);
        return Within(Root, Path.GetFullPath(path)) ? path : throw FileErrors.Store(SpoFileStoreException.UnsafePath, name);
    }

    // No folder between the root and the content may be a link: it could lead anywhere.
    private void CheckFolders(string path)
    {
        var second = Path.GetDirectoryName(path)!; // Safe: PathOf puts two folders under the root
        foreach (var folder in new[] { Path.GetDirectoryName(second)!, second })
            if (new DirectoryInfo(folder).LinkTarget is not null)
                throw FileErrors.Store(SpoFileStoreException.UnsafePath, name);
    }

    public void Write(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256) =>
        // Safe: with async false nothing is awaited that is not already complete.
        WriteCoreAsync(false, id, content, CancellationToken.None).GetAwaiter().GetResult();

    public Task WriteAsync(Guid id, Stream content, long expectedSize, ReadOnlyMemory<byte> expectedSha256, CancellationToken cancellationToken) =>
        WriteCoreAsync(true, id, content, cancellationToken);

    private async Task WriteCoreAsync(bool async, Guid id, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = PathOf(id);
        var folder = Path.GetDirectoryName(path)!; // Safe: as above
        CheckFolders(path);
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(folder);
        else
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        CheckFolders(path);
        var temp = path + "." + SpoGuid.NewVersion7().ToString("N") + TempSuffix;
        var open = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = async ? FileOptions.Asynchronous : FileOptions.None };
        if (!OperatingSystem.IsWindows())
            open.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var file = new FileStream(temp, open))
            {
                if (async)
                    await content.CopyToAsync(file, BufferSize, cancellationToken).ConfigureAwait(false);
                else
                    content.CopyTo(file, BufferSize);
                cancellationToken.ThrowIfCancellationRequested();
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp); // nothing there after the move
        }
    }

    public Stream OpenRead(Guid id) => Open(id, FileOptions.SequentialScan);

    public Task<Stream> OpenReadAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<Stream>(Open(id, FileOptions.Asynchronous | FileOptions.SequentialScan));
    }

    private FileStream Open(Guid id, FileOptions options)
    {
        var path = PathOf(id);
        CheckFolders(path);
        try
        {
            if (new FileInfo(path).LinkTarget is not null)
                throw FileErrors.Store(SpoFileStoreException.UnsafePath, name);
            return new FileStream(path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read | FileShare.Delete, Options = options });
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Content a row names and the folder does not hold is content that differs from the row.
            throw FileErrors.Store(SpoFileStoreException.ContentMismatch, name);
        }
    }

    public void Delete(Guid id)
    {
        var path = PathOf(id);
        CheckFolders(path);
        if (File.Exists(path))
            File.Delete(path);
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Delete(id);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<Guid> ListAsync(DateTimeOffset olderThan, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        if (!Directory.Exists(Root))
            yield break;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var file in new DirectoryInfo(Root).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Only what this store wrote: a name that is an id, in its place.
            if (Guid.TryParseExact(file.Name, "N", out var id) && file.LastWriteTimeUtc < olderThan.UtcDateTime
                && string.Equals(file.FullName, PathOf(id), StringComparison.Ordinal))
                yield return id;
        }
    }
}
