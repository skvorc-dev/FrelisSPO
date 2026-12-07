using Frelis.SPO.Abstractions.Providers;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// The database a <see cref="ISpoDataLayerResolver"/> chose: a key and how to reach it (card P1.F10.13; experimental, D-64).
/// </summary>
/// <remarks>
/// <para>
/// The key is a short, stable text, such as a tenant id: the factory keeps one activated layer per key (one schema check per database,
/// D-122, its own statement cache) and the key is the only part of a target that appears in a message, log line or trace.
/// </para>
/// <para>
/// A provider made from a provider key or a factory belongs to the target's layer and is released when that layer is evicted or the
/// factory is disposed (its connection pool closes). A provider the application passes in stays the application's and is never
/// disposed (D-59).
/// </para>
/// </remarks>
public sealed class SpoDataLayerTarget
{
    /// <summary>The longest key, in characters.</summary>
    public const int MaxKeyLength = 128;

    private SpoDataLayerTarget(string key, ISpoProvider? provider, string? connectionString, string? providerKey, ISpoProviderFactory? factory, SpoProviderSettings? settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length > MaxKeyLength || key.Any(char.IsControl))
            throw new ArgumentException($"A target key has at most {MaxKeyLength} characters and no control characters.", nameof(key));
        Key = key;
        Provider = provider;
        ConnectionString = connectionString;
        ProviderKey = providerKey;
        Factory = factory;
        Settings = settings;
    }

    /// <summary>The key of the target; compared exactly (ordinal).</summary>
    public string Key { get; }

    internal ISpoProvider? Provider { get; }

    internal string? ConnectionString { get; }

    internal string? ProviderKey { get; }

    internal ISpoProviderFactory? Factory { get; }

    internal SpoProviderSettings? Settings { get; }

    /// <summary>A target whose provider is chosen by key from the registered provider factories, with its settings.</summary>
    /// <param name="key">The target's key, at most <see cref="MaxKeyLength"/> characters and no control characters.</param>
    /// <param name="providerKey">The provider key, for example <c>sqlite</c> or <c>postgresql</c>; an unknown key is <c>SPO1133</c> at the target's first use.</param>
    /// <param name="settings">The connection string and the provider's options.</param>
    /// <returns>The target; its provider belongs to the target's layer.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty, too long or has a control character.</exception>
    public static SpoDataLayerTarget FromProviderKey(string key, string providerKey, SpoProviderSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        ArgumentNullException.ThrowIfNull(settings);
        return new(key, null, null, providerKey, null, settings);
    }

    /// <summary>A target whose provider a provider factory creates from settings.</summary>
    /// <param name="key">The target's key, at most <see cref="MaxKeyLength"/> characters and no control characters.</param>
    /// <param name="factory">The provider factory.</param>
    /// <param name="settings">The connection string and the provider's options.</param>
    /// <returns>The target; its provider belongs to the target's layer.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty, too long or has a control character.</exception>
    public static SpoDataLayerTarget FromFactory(string key, ISpoProviderFactory factory, SpoProviderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(settings);
        return new(key, null, null, null, factory, settings);
    }

    /// <summary>A target on a provider the application created, for example one over its own connection source.</summary>
    /// <param name="key">The target's key, at most <see cref="MaxKeyLength"/> characters and no control characters.</param>
    /// <param name="provider">The provider; it stays the application's and is never disposed by FrankenSPO (D-59).</param>
    /// <param name="connectionString">The connection string, or null for a provider that owns its connection source; a string that does not fit the provider is <c>SPO1032</c>.</param>
    /// <returns>The target.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty, too long or has a control character.</exception>
    public static SpoDataLayerTarget FromProvider(string key, ISpoProvider provider, string? connectionString = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new(key, provider, connectionString, null, null, null);
    }

    /// <summary>The key; never any part of the connection.</summary>
    /// <returns><see cref="Key"/>.</returns>
    public override string ToString() => Key;
}
