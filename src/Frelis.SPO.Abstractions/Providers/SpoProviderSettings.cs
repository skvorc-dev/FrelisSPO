using System.Collections;
using System.Diagnostics;

namespace Frelis.SPO.Abstractions.Providers;

/// <summary>The settings a provider factory creates a provider from: the connection string and the provider's options (card P1.F9.2).</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). A flat, read-only view of keys and values; keys are compared without regard to case. It is copied when it
/// is created, so a later change to the source does not reach it, and it offers no way to change it.
/// </para>
/// <para>
/// A connection string is a secret: neither <see cref="ToString"/> nor the debugger display shows any value, only the keys.
/// </para>
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
public sealed class SpoProviderSettings : IReadOnlyDictionary<string, string?>
{
    /// <summary>The key of the connection string.</summary>
    public const string ConnectionStringKey = "ConnectionString";

    private readonly Dictionary<string, string?> values;

    /// <summary>Creates settings from keys and values.</summary>
    /// <param name="values">The settings; a key given twice, in any case, is an error.</param>
    /// <exception cref="ArgumentException">A key is empty or given twice.</exception>
    public SpoProviderSettings(IEnumerable<KeyValuePair<string, string?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        this.values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(values));
            if (!this.values.TryAdd(key, value))
                throw new ArgumentException($"The setting '{key}' is given twice.", nameof(values));
        }
    }

    /// <summary>Settings with only a connection string.</summary>
    /// <param name="connectionString">The connection string.</param>
    /// <returns>The settings.</returns>
    public static SpoProviderSettings FromConnectionString(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new SpoProviderSettings([new KeyValuePair<string, string?>(ConnectionStringKey, connectionString)]);
    }

    /// <summary>The connection string, or null when none is set.</summary>
    public string? ConnectionString => values.GetValueOrDefault(ConnectionStringKey);

    /// <inheritdoc />
    public string? this[string key] => values[key];

    /// <inheritdoc />
    public IEnumerable<string> Keys => values.Keys;

    /// <inheritdoc />
    public IEnumerable<string?> Values => values.Values;

    /// <inheritdoc />
    public int Count => values.Count;

    /// <inheritdoc />
    public bool ContainsKey(string key) => values.ContainsKey(key);

    /// <inheritdoc />
    public bool TryGetValue(string key, out string? value) => values.TryGetValue(key, out value);

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, string?>> GetEnumerator() => values.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The keys only, never a value: a connection string is a secret.</summary>
    /// <returns>For example <c>SpoProviderSettings [ConnectionString, SchemaChangeCounter]</c>.</returns>
    public override string ToString() => $"SpoProviderSettings [{string.Join(", ", values.Keys.Order(StringComparer.OrdinalIgnoreCase))}]";
}
