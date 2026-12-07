namespace Frelis.SPO.Core.Data;

/// <summary>A provider that creates and checks a key the database generates (D-135, card P1.F20.1).</summary>
/// <remarks>A model with such a key on a provider without this fails at activation (SPO1491), never a silent plain column.</remarks>
internal interface IDatabaseKeyProvider
{
    /// <summary>Whether the generated column can be part of a key together with the tenant column (SQLite cannot: SPO1492).</summary>
    bool GeneratesKeyInTenantMode { get; }
}
