namespace Frelis.SPO.Abstractions.Providers;

/// <summary>A storage provider as seen by Core.</summary>
/// <remarks>It declares what it can enforce and opens connections. Sync and async members do the same work; the async ones never block on async code.</remarks>
public interface ISpoProvider
{
    /// <summary>A short provider name, used in messages.</summary>
    string Name { get; }

    /// <summary>The capabilities this provider enforces.</summary>
    IReadOnlySet<SpoCapability> Capabilities { get; }

    /// <summary>The longest table or column name the provider stores, in characters. Checked at model activation (D-60).</summary>
    int MaxIdentifierLength { get; }

    /// <summary>The most parameters one command can carry. An entity with more columns than this is rejected at model activation (D-60).</summary>
    int MaxParameters { get; }

    /// <summary>Whether the provider owns a connection source (D-59) and opens connections without a connection string.</summary>
    bool HasConnectionSource => false;

    /// <summary>Opens a connection using the provider's connection source (D-59).</summary>
    /// <returns>A connection with the provider's settings applied.</returns>
    ISpoConnection Open() => throw new NotSupportedException();

    /// <summary>Opens a connection with the provider's settings applied.</summary>
    /// <param name="connectionString">The provider's connection string.</param>
    /// <remarks>Raw SQL is not part of this contract; the connection offers row access only.</remarks>
    ISpoConnection Open(string connectionString);

    /// <summary>The async twin of <see cref="Open()"/>: opens a connection from the provider's connection source without blocking (D-59, D-81).</summary>
    /// <param name="cancellationToken">Cancels the open, before it starts and while it runs.</param>
    /// <returns>A connection with the provider's settings applied.</returns>
    /// <remarks>
    /// Experimental (D-64). The default calls <see cref="Open()"/> after checking the token: right for an in-process database such as
    /// SQLite. A provider that opens over a network overrides it with the driver's async open.
    /// </remarks>
    ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Open());
    }

    /// <summary>The async twin of <see cref="Open(string)"/>: opens a connection without blocking (D-81).</summary>
    /// <param name="connectionString">The provider's connection string.</param>
    /// <param name="cancellationToken">Cancels the open, before it starts and while it runs.</param>
    /// <returns>A connection with the provider's settings applied.</returns>
    /// <remarks>Experimental (D-64). The default calls <see cref="Open(string)"/> after checking the token, as <see cref="OpenAsync(CancellationToken)"/> does.</remarks>
    ValueTask<ISpoConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Open(connectionString));
    }
}
