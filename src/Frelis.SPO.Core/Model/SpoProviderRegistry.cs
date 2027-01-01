using System.ComponentModel;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>The provider factories a data layer can choose by key (D-85, card P1.F9.2).</summary>
/// <remarks>
/// Experimental (D-64). The Frelis SPO generator fills it: every project that references a provider package registers that
/// package's factory in a module initializer, with a direct <c>new</c>, so no reflection or assembly scanning is involved. A model
/// library and the application may both register the same factory; that is harmless. Safe to use from several threads.
/// </remarks>
public static class SpoProviderRegistry
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, ISpoProviderFactory> Factories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Registers a provider factory under its key.</summary>
    /// <param name="factory">The factory.</param>
    /// <exception cref="SpoModelException">Another factory type is already registered under the key (SPO1134).</exception>
    /// <remarks>The same key with a factory of the same type again is ignored: the first registration stays.</remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Register(ISpoProviderFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var key = factory.Key;
        ArgumentException.ThrowIfNullOrWhiteSpace(key, nameof(factory));
        lock (Gate)
        {
            if (Factories.TryGetValue(key, out var existing))
            {
                if (existing.GetType() != factory.GetType())
                    throw new SpoModelException(SpoModelException.ProviderKeyConflict,
                        CoreMessages.ModelProviderKeyConflict(key, existing.GetType().FullName ?? existing.GetType().Name, factory.GetType().FullName ?? factory.GetType().Name));
                return;
            }
            Factories.Add(key, factory);
        }
    }

    /// <summary>The registered keys, sorted.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IReadOnlyList<string> Keys
    {
        get
        {
            lock (Gate)
                return [.. Factories.Keys.Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>Looks up a provider without including a configuration value in an error.</summary>
    internal static ISpoProviderFactory? Find(string key)
    {
        lock (Gate)
            return Factories.GetValueOrDefault(key);
    }

    /// <summary>The factory of a key; an unknown key is SPO1133, which lists the registered keys.</summary>
    internal static ISpoProviderFactory Resolve(string key)
    {
        if (Find(key) is { } factory)
            return factory;
        var known = Keys;
        throw new SpoModelException(SpoModelException.UnknownProviderKey,
            CoreMessages.ModelUnknownProviderKey(key, known.Count == 0 ? "-" : string.Join(", ", known)));
    }
}
