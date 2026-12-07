namespace Frelis.SPO.Core.Model;

/// <summary>Lets a provider turn on the schema check at every open (D-122) for an option of its own that only works with it.</summary>
/// <remarks>
/// Internal: providers reach it through <c>InternalsVisibleTo</c>; it is not part of the public API. The application's own switch is
/// <see cref="SpoModelBuilder.CheckSchemaOnEveryOpen"/>; either one is enough.
/// </remarks>
internal interface ISchemaCheckOnEveryOpen
{
    /// <summary>True when the provider was configured with an option that reads schema state at every open.</summary>
    bool CheckSchemaOnEveryOpen { get; }
}
