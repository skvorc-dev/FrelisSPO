using Microsoft.Data.Sqlite;

namespace Frelis.SPO.Provider.SQLite;

/// <summary>The settings of a <see cref="SqliteProvider"/>, chosen once when the provider is created.</summary>
public sealed class SqliteProviderOptions
{
    /// <summary>
    /// Turns the pool of ready connections on (the default) or off, for a data layer and for <c>OpenObjectSpace(connectionString)</c>.
    /// With it off every ObjectSpace opens its own connection and the connection hook runs once per ObjectSpace, as before the pool existed.
    /// </summary>
    /// <remarks>
    /// Experimental (D-64, D-196). A model pools its opens by connection string (see <c>SpoModel.ClearConnectionPools</c>); a connection string
    /// with <c>Pooling=False</c> and an in-memory database are never pooled. <see cref="SqliteProvider.Open(string)"/> never pools.
    /// </remarks>
    public bool PoolConnections { get; set; } = true;

    internal const int DefaultBusyTimeoutMilliseconds = 5000;

    /// <summary>How long a statement waits for a lock another connection holds, in milliseconds (SQLite's busy timeout).</summary>
    internal int BusyTimeoutMilliseconds { get; private set; } = DefaultBusyTimeoutMilliseconds;

    /// <summary>
    /// Sets how long a statement waits for a lock another connection holds (for example a second copy of the application that is
    /// writing) before it fails with <see cref="Frelis.SPO.Abstractions.Exceptions.SpoLockTimeoutException"/> (SPO1113). The default is
    /// 5 seconds. A commit waits for the write lock as long as the model's <c>UseLockWait</c>, not this value.
    /// </summary>
    /// <value>Zero fails at once. The provider uses whole milliseconds.</value>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or exceeds <see cref="int.MaxValue"/> milliseconds.</exception>
    /// <remarks>Experimental (D-64). It applies to connections the provider opens; a connection the application passes in keeps its own.</remarks>
    public TimeSpan BusyTimeout
    {
        get => TimeSpan.FromMilliseconds(BusyTimeoutMilliseconds);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromMilliseconds(int.MaxValue));
            BusyTimeoutMilliseconds = (int)value.TotalMilliseconds;
        }
    }

    /// <summary>
    /// Sets the durability level of a commit. The default is <see cref="SqliteSynchronousMode.Full"/>: a committed transaction survives a
    /// power loss. <see cref="SqliteSynchronousMode.Normal"/> is faster in WAL mode, but the last transactions can be lost after a power
    /// loss or an operating-system crash (never the consistency of the file, and a crash of the application alone loses nothing).
    /// </summary>
    /// <remarks>Experimental (D-64). It applies to every connection the provider opens, including in-memory ones, where it has no effect.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The mode is undefined.</exception>
    public SqliteSynchronousMode SynchronousMode
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = SqliteSynchronousMode.Full;

    /// <summary>The hook that runs on every connection the provider opens, or null when none is set.</summary>
    internal Action<SqliteConnection>? ConnectionOpened { get; private set; }

    /// <summary>
    /// Runs <paramref name="hook"/> after the provider opens a connection or first prepares an application-owned connection.
    /// Use it to register SQL functions and collations required by the schema, such as an index on <c>app_lower(Name)</c>.
    /// A later call replaces an earlier one.
    /// </summary>
    /// <param name="hook">The hook, also used for connections opened in <c>CheckOnly</c> mode.</param>
    /// <returns>This object, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hook"/> is null.</exception>
    /// <remarks>
    /// The hook runs once per connection object, including connections pooled for reuse across ObjectSpaces. Read per-request state
    /// inside a registered function when it is called. The hook runs with full access to the connection.
    /// A hook failure throws <see cref="SpoConnectionHookException"/> (<c>SPO1023</c>) with the original exception as its inner exception.
    /// The provider disposes connections it opened on failure. The application owns connections it supplied.
    /// </remarks>
    public SqliteProviderOptions OnConnectionOpened(Action<SqliteConnection> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ConnectionOpened = hook;
        return this;
    }
}
