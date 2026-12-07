using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.Files;

/// <summary>One registered store: the application's enum value, the name rows keep, the store and its own limits; no store object for the database.</summary>
internal sealed record FileStoreEntry(Enum Value, string Name, ISpoFileStore? External, FileLimits Limits)
{
    /// <summary>Whether the content is kept in the database of the file's row, in the row's transaction (card P1.F5d.4).</summary>
    public bool IsDatabase => External is null;

    /// <summary>The application's store; only asked of an entry that is not the database.</summary>
    public ISpoFileStore Store => External ?? throw new InvalidOperationException("The database store has no store object.");
}

/// <summary>
/// The stores of a model (D-90, card P1.F5d.3). A new file goes to the store of its property, else of its class, else the default; the
/// row keeps the store's name, and its content is opened through that name for as long as the row lives.
/// </summary>
/// <remarks>
/// The name is the enum member's unless one is given, so a renamed member keeps its rows when the old name is given. Names are compared
/// ordinally and are unique. A registry never changes after it is built.
/// </remarks>
internal sealed class FileStoreRegistry
{
    /// <summary>The length of the <c>Store</c> column.</summary>
    public const int MaxNameLength = 64;

    private readonly Dictionary<Enum, FileStoreEntry> byValue = [];
    private readonly Dictionary<string, FileStoreEntry> byName = new(StringComparer.Ordinal);
    private readonly FileStoreEntry fallback;

    public FileStoreRegistry(IEnumerable<(Enum Value, string? Name, ISpoFileStore? Store, FileLimits? Limits)> stores, Enum? defaultValue)
    {
        ArgumentNullException.ThrowIfNull(stores);
        foreach (var (value, given, store, limits) in stores)
        {
            ArgumentNullException.ThrowIfNull(value);
            var name = given ?? value.ToString();
            if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name != name.Trim())
                throw FileErrors.Registration(SpoModelException.FileStoreNameInvalid, value.ToString());
            var entry = new FileStoreEntry(value, name, store, limits ?? FileLimits.Default);
            if (!byValue.TryAdd(value, entry))
                throw FileErrors.Registration(SpoModelException.FileStoreRegisteredTwice, value.ToString());
            if (!byName.TryAdd(name, entry))
                throw FileErrors.Registration(SpoModelException.FileStoreNameTaken, name);
        }
        fallback = defaultValue is null
            ? throw FileErrors.Registration(SpoModelException.FileStoreDefaultMissing, string.Empty)
            : Of(defaultValue);
    }

    /// <summary>The stores outside the database.</summary>
    public IEnumerable<FileStoreEntry> External => byName.Values.Where(static entry => !entry.IsDatabase);

    /// <summary>A database entry, or null.</summary>
    public FileStoreEntry? Database => byName.Values.FirstOrDefault(static entry => entry.IsDatabase);

    /// <summary>Whether a registered store is the database.</summary>
    public bool HasDatabase => byValue.Values.Any(static entry => entry.IsDatabase);

    /// <summary>The store of a registered value; a value that is not registered is an error, never the default.</summary>
    public FileStoreEntry Of(Enum value) =>
        byValue.TryGetValue(value, out var entry) ? entry : throw FileErrors.Registration(SpoModelException.FileStoreNotRegistered, value.ToString());

    /// <summary>The store a new file goes to.</summary>
    public FileStoreEntry Resolve(Enum? ofProperty, Enum? ofClass) => (ofProperty ?? ofClass) is { } chosen ? Of(chosen) : fallback;

    /// <summary>The store a stored row names, or null when it is not registered.</summary>
    public FileStoreEntry? TryNamed(string name) => byName.GetValueOrDefault(name);

    /// <summary>The store a stored row names.</summary>
    public FileStoreEntry Named(string name) =>
        byName.TryGetValue(name, out var entry) ? entry : throw FileErrors.Store(SpoFileStoreException.UnknownStore, name);
}
