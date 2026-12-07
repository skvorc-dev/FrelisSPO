namespace Frelis.SPO.Abstractions.Providers;

/// <summary>Creates a provider from settings, for a data layer chosen by key (D-85, card P1.F9.2).</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). A provider package ships one factory and marks it with <see cref="SpoProviderFactoryAttribute"/>; the
/// FrankenSPO generator then registers it in every project that references the package, without reflection.
/// </para>
/// <para>
/// A factory fails closed: a setting key it does not know, or a value it cannot read, is an error that names the key and never
/// the value. The provider it creates belongs to the data layer and is disposed with the factory of ObjectSpaces.
/// </para>
/// </remarks>
public interface ISpoProviderFactory
{
    /// <summary>The provider key, lower-case: <c>sqlite</c>, <c>postgresql</c>, <c>sqlserver</c>.</summary>
    string Key { get; }

    /// <summary>Creates a provider from the settings.</summary>
    /// <param name="settings">The connection string and the provider's options.</param>
    /// <returns>A new provider. When it has no connection source of its own, the data layer opens it with <see cref="SpoProviderSettings.ConnectionString"/>.</returns>
    ISpoProvider Create(SpoProviderSettings settings);
}
