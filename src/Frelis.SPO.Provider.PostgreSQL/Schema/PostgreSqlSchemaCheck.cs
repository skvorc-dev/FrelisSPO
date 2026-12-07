namespace Frelis.SPO.Provider.PostgreSQL.Schema;

/// <summary>How a PostgreSQL connection tells the model that the schema it already checked has not changed (D-117).</summary>
internal enum PostgreSqlSchemaCheck
{
    /// <summary>No token: the full check runs at every open. Used by the tests to compare the three ways.</summary>
    Full,

    /// <summary>One catalog fingerprint of the model's tables per open (P1.F6a.7); the default.</summary>
    Fingerprint,

    /// <summary>
    /// The administrator's schema change counter in front of the fingerprint (P1.F6a.8), switched on by
    /// <see cref="PostgreSqlProviderOptions.UseSchemaChangeCounter"/>; falls back to the fingerprint whenever the counter cannot be trusted.
    /// </summary>
    Counter,
}
