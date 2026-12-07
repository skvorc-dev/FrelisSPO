using System.Globalization;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.Files;

/// <summary>The settings of the file tables, given to <c>SpoModelBuilder.UseFileStorage</c> (D-90, card P1.F5d.1a).</summary>
/// <remarks>
/// <para>Experimental (D-64). Content goes to the database, to a folder, or to a store of the application's own.</para>
/// <para>
/// A switch holds for the whole family of its root, <see cref="SpoFile"/> or <see cref="SpoImage"/>. A switch set here wins over the
/// model-wide <c>UseSoftDelete</c> and <c>UseVersioning</c>, whichever is called first; without either, both are on.
/// </para>
/// </remarks>
public sealed class SpoFileStorageBuilder
{
    internal bool? FileSoftDelete { get; private set; }

    internal bool? FileVersioning { get; private set; }

    internal bool? ImageSoftDelete { get; private set; }

    internal bool? ImageVersioning { get; private set; }

    private readonly List<(Enum Value, string? Name, ISpoFileStore? Store, FileLimits? Limits)> stores = [];
    private readonly List<string> roots = [];
    private readonly Type? storeType;
    private Enum? fallback;
    private FileLimits limits = FileLimits.Default;
    private string? stagingFolder;
    private bool verifyOnRead;
    private ISpoFileScanner? scanner;

    internal SpoFileStorageBuilder(Type? storeType = null) => this.storeType = storeType;

    /// <summary>Registers a store under a value of the application's store enum.</summary>
    /// <param name="value">The value of the enum given to <c>UseFileStorage</c>.</param>
    /// <param name="store">The store.</param>
    /// <param name="configure">The store's name and limits, or null for the member's name and no limits of its own.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not of the store enum.</exception>
    public SpoFileStorageBuilder Add(Enum value, ISpoFileStore store, Action<SpoFileStoreOptions>? configure = null)
    {
        OfStoreType(value);
        ArgumentNullException.ThrowIfNull(store);
        var options = new SpoFileStoreOptions();
        configure?.Invoke(options);
        stores.Add((value, options.StoreName, store, options.Limits));
        return this;
    }

    /// <summary>Keeps content in the database of the model, under a value of the application's store enum (card P1.F5d.4).</summary>
    /// <param name="value">The value of the enum given to <c>UseFileStorage</c>.</param>
    /// <param name="configure">The store's name and limits, or null.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// The content is written and removed in the transaction of the file's row, in pieces, to the tables <c>spo_file_content</c> and
    /// <c>spo_image_content</c> of the module <c>frankenspo.files</c>: registering the first database store is a migration. Space that
    /// removed content leaves in a database file is given back by the database's own means, as SQLite's <c>VACUUM</c>.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not of the store enum.</exception>
    public SpoFileStorageBuilder AddDatabase(Enum value, Action<SpoFileStoreOptions>? configure = null)
    {
        OfStoreType(value);
        var options = new SpoFileStoreOptions();
        configure?.Invoke(options);
        stores.Add((value, options.StoreName, null, options.Limits));
        return this;
    }

    /// <summary>Keeps content in a folder, one file per content, named by the file's id (card P1.F5d.5a).</summary>
    /// <param name="value">The value of the enum given to <c>UseFileStorage</c>.</param>
    /// <param name="root">The folder; made absolute once, and created at the first write.</param>
    /// <param name="configure">The store's name and limits, or null.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <remarks>
    /// <b>No two models, and no two databases, may share a folder:</b> removing orphans deletes what the model's own rows do not explain, and
    /// nothing can check this. The folder takes no part in the database transaction: content is written before the commit's transaction opens and
    /// removed after a commit that removes its row, so a commit that fails can leave content nobody refers to, for the removal of orphans.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not of the store enum.</exception>
    public SpoFileStorageBuilder AddFileSystem(Enum value, string root, Action<SpoFileStoreOptions>? configure = null)
    {
        OfStoreType(value);
        var options = new SpoFileStoreOptions();
        configure?.Invoke(options);
        var store = new FileSystemFileStore(root, options.StoreName ?? value.ToString());
        roots.Add(store.Root);
        stores.Add((value, options.StoreName, store, options.Limits));
        return this;
    }

    /// <summary>The store new files go to when nothing else names one. A model that registers stores needs it.</summary>
    /// <param name="value">A registered value of the store enum.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not of the store enum.</exception>
    public SpoFileStorageBuilder Default(Enum value)
    {
        OfStoreType(value);
        fallback = value;
        return this;
    }

    /// <summary>As <see cref="MaxSize(long)"/>, written as <c>"500"</c>, <c>"64KB"</c>, <c>"20MB"</c> or <c>"1GB"</c> (1 KB is 1024 bytes).</summary>
    /// <param name="size">The size.</param>
    /// <returns>This object, for chaining.</returns>
    public SpoFileStorageBuilder MaxSize(string size) => MaxSize(FileLimits.ParseSize(size));

    /// <summary>The largest content of any file, in bytes.</summary>
    /// <param name="bytes">At least zero.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoFileStorageBuilder MaxSize(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        limits = limits.And(new FileLimits { MaxSize = bytes });
        return this;
    }

    /// <summary>The most pixels any image may declare; without it fifty million.</summary>
    /// <param name="pixels">At least one.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoFileStorageBuilder MaxPixels(long pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        limits = limits with { MaxPixels = pixels };
        return this;
    }

    /// <summary>The media types any file may have: <c>"application/pdf"</c>, or a family as <c>"image/*"</c>.</summary>
    /// <param name="types">At least one type.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoFileStorageBuilder AllowedTypes(params string[] types)
    {
        limits = limits.AllowingOnly(FileLimits.Checked(types));
        return this;
    }

    /// <summary>Where large content waits until the commit, under a folder named after the table prefix; without it the system's temp folder.</summary>
    /// <param name="path">A full path.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoFileStorageBuilder StagingFolder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        stagingFolder = Path.GetFullPath(path);
        return this;
    }

    /// <summary>Checks content against its row while it is read, so a changed copy fails the read at its end.</summary>
    /// <param name="enabled">Whether to check.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoFileStorageBuilder VerifyOnRead(bool enabled = true)
    {
        verifyOnRead = enabled;
        return this;
    }

    /// <summary>Checks every new content with the application's scanner before it can be stored (card P1.F5d.6).</summary>
    /// <param name="scanner">The scanner; calling this again replaces it.</param>
    /// <returns>This builder, for chaining.</returns>
    public SpoFileStorageBuilder UseScanner(ISpoFileScanner scanner)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        this.scanner = scanner;
        return this;
    }

    /// <summary>The names of the members of the store enum, or none when the builder was made without one.</summary>
    internal IEnumerable<string> StoreNames => storeType is null ? [] : Enum.GetNames(storeType);

    // Card P1.F5d.13: the configuration is the layer below the application's code. A switch, the staging folder and a store the code
    // registered stay as they are; limits only add up (the stricter wins, as everywhere); a store only the configuration names becomes a
    // file-system store. Idempotent, so a model registered twice is not changed twice. The names were checked against StoreNames.
    internal void ApplyConfiguration(FileConfiguration configuration)
    {
        FileSoftDelete ??= configuration.FileSoftDelete;
        FileVersioning ??= configuration.FileVersioning;
        ImageSoftDelete ??= configuration.ImageSoftDelete;
        ImageVersioning ??= configuration.ImageVersioning;
        if (configuration.MaxSize is { } size)
            MaxSize(size);
        if (configuration.MaxPixels is { } pixels)
            limits = limits with { MaxPixels = Math.Min(limits.MaxPixels, pixels) };
        if (configuration.AllowedTypes is { } types && !allowedByConfiguration)
        {
            AllowedTypes(types);
            allowedByConfiguration = true;
        }
        stagingFolder ??= configuration.StagingRoot is { } staging ? Path.GetFullPath(staging) : null;
        foreach (var (name, root) in configuration.Stores)
        {
            var value = (Enum)Enum.Parse(storeType!, name, ignoreCase: true); // Safe: the name is one of StoreNames.
            if (!stores.Exists(store => store.Value.Equals(value)))
                AddFileSystem(value, root);
        }
    }

    private bool allowedByConfiguration;

    // What the model keeps: a later change of this builder does not reach it.
    internal FileStorage Build()
    {
        CheckFolders();
        return new(stores.Count == 0 && fallback is null ? null : new FileStoreRegistry(stores, fallback), limits, stagingFolder, verifyOnRead) { Scanner = scanner };
    }

    // The folders of stores and of staging stand apart: what removes the content of one never finds the files of another.
    private void CheckFolders()
    {
        var all = stagingFolder is null ? roots : [.. roots, FileSystemFileStore.Canonical(stagingFolder)];
        for (var i = 0; i < all.Count; i++)
            for (var j = i + 1; j < all.Count; j++)
                if (FileSystemFileStore.Within(all[i], all[j]) || FileSystemFileStore.Within(all[j], all[i]))
                    throw FileErrors.Registration(SpoModelException.FileFoldersNest, all[j]);
        foreach (var store in stores.Select(static s => s.Store).OfType<FileSystemFileStore>())
            if (store.HasLinkOut())
                throw FileErrors.Registration(SpoModelException.FileFolderLinksOut, store.Root);
    }

    private void OfStoreType(Enum value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (storeType is not null && value.GetType() != storeType)
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, "A file store value is of the enum {0}.", storeType.Name), nameof(value));
    }

    /// <summary>Switches soft delete of a file table on or off.</summary>
    /// <typeparam name="TFile"><see cref="SpoFile"/> or <see cref="SpoImage"/>.</typeparam>
    /// <param name="enabled">Whether a delete marks the row instead of removing it.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><typeparamref name="TFile"/> is not one of the two roots.</exception>
    public SpoFileStorageBuilder SoftDelete<TFile>(bool enabled) where TFile : SpoFileBase
    {
        if (IsImage<TFile>())
            ImageSoftDelete = enabled;
        else
            FileSoftDelete = enabled;
        return this;
    }

    /// <summary>Switches the row version of a file table on or off.</summary>
    /// <typeparam name="TFile"><see cref="SpoFile"/> or <see cref="SpoImage"/>.</typeparam>
    /// <param name="enabled">Whether an update checks and raises the version.</param>
    /// <returns>This builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><typeparamref name="TFile"/> is not one of the two roots.</exception>
    public SpoFileStorageBuilder Versioning<TFile>(bool enabled) where TFile : SpoFileBase
    {
        if (IsImage<TFile>())
            ImageVersioning = enabled;
        else
            FileVersioning = enabled;
        return this;
    }

    // A subclass would suggest a setting of its own; there is one per table family.
    private static bool IsImage<TFile>() =>
        typeof(TFile) == typeof(SpoImage) ? true
        : typeof(TFile) == typeof(SpoFile) ? false
        : throw new ArgumentException("A file switch is set for SpoFile or SpoImage, for the whole family.", nameof(TFile));
}
