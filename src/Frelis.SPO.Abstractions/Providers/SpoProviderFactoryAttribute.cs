namespace Frelis.SPO.Abstractions.Providers;

/// <summary>Marks the provider factory of a provider assembly, so the FrankenSPO generator registers it (card P1.F9.2).</summary>
/// <remarks>
/// Experimental (D-64). In every project that references an assembly with this attribute and FrankenSPO Core, the generator emits
/// a module initializer that registers the factory with a direct <c>new</c>: no reflection, no assembly scanning, and the type
/// stays in a trimmed build. The factory type must be public, implement <see cref="ISpoProviderFactory"/> and have a public
/// constructor without parameters.
/// </remarks>
/// <param name="factoryType">The factory type.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class SpoProviderFactoryAttribute(Type factoryType) : Attribute
{
    /// <summary>The factory type.</summary>
    public Type FactoryType { get; } = factoryType ?? throw new ArgumentNullException(nameof(factoryType));
}
