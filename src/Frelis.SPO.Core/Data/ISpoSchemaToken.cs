using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Data;

/// <summary>What a provider connection tells the model so that the schema is checked once, not at every open (D-122, D-117).</summary>
/// <remarks>
/// <para>
/// Internal to Core and the providers. By default the model uses only <see cref="DatabaseIdentity"/>: it runs the full check at the
/// first open of a database and remembers the identity with the schema mode; later opens of the same identity run no schema statement.
/// A connection that does not implement this interface, or has no identity, is checked at every open.
/// </para>
/// <para>
/// <see cref="ReadSchemaToken"/> is read when the model or the provider's connection checks at every open.
/// Two equal tokens must mean the same database with a schema that has not changed in between: the model skips the schema check for a
/// token it has already checked with the same schema mode. A token that changes forces a new check. A provider with a built-in schema
/// change counter returns it (SQLite: <c>schema_version</c>, with a hash of the model tables' definitions). A provider without one
/// returns a fingerprint of exactly the catalog values its check compares for the model's tables, read in one query that needs no extra
/// rights and creates nothing (PostgreSQL). The model records a token only when it read the same token before and after a successful
/// check, so a change made during the check is never trusted.
/// </para>
/// </remarks>
internal interface ISpoSchemaToken
{
    /// <summary>Whether this connection uses a schema token on every open by default.</summary>
    bool UsesSchemaTokenByDefault => false;

    /// <summary>
    /// The identity of the connection's database, without running a statement, or <see langword="null"/> when a successful check in
    /// <paramref name="mode"/> must not be remembered.
    /// </summary>
    /// <param name="mode">The schema mode of the open.</param>
    /// <returns>
    /// A string that is equal for two connections only when they are on the same database: the database file's full path, or the
    /// connection string of the source. <see langword="null"/> for a database that is new on every connection (in memory, temporary),
    /// and when the check may create tables inside a transaction the application can still roll back.
    /// </returns>
    string? DatabaseIdentity(SpoSchemaMode mode);

    /// <summary>Reads the token of the connection's database for <paramref name="model"/> and <paramref name="mode"/>, or <see langword="null"/> when it cannot be trusted across opens.</summary>
    /// <param name="model">The schema the check compares; a fingerprinting provider covers exactly its tables.</param>
    /// <param name="mode">The schema mode of the open; a provider returns <see langword="null"/> for a mode its token does not cover.</param>
    string? ReadSchemaToken(SchemaModel model, SpoSchemaMode mode);
}
