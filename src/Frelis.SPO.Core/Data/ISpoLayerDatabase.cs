namespace Frelis.SPO.Core.Data;

/// <summary>A provider whose database may live only while a connection to it is open: an in-memory SQLite database (P1.F9.1b).</summary>
/// <remarks>
/// A data layer asks it once, when the layer is created, and keeps one anchor connection open for the layer's lifetime, so every
/// ObjectSpace of the layer sees the same database and the database is gone when the factory is disposed.
/// </remarks>
internal interface ISpoLayerDatabase
{
    /// <summary>The connection string the layer uses, and whether it needs an anchor connection.</summary>
    /// <param name="connectionString">The connection string the application gave.</param>
    /// <param name="needsAnchor">True when the database lives only while a connection is open.</param>
    string PrepareLayerConnectionString(string connectionString, out bool needsAnchor);

    /// <summary>Opens the anchor connection of a layer whose database lives only while a connection is open.</summary>
    IDisposable OpenAnchor(string connectionString);

    /// <summary>Starts a pool of ready connections for a layer's connection string; disposing the result closes every idle connection (audit finding 6).</summary>
    /// <param name="connectionString">The connection string the layer uses (after <see cref="PrepareLayerConnectionString"/>).</param>
    IDisposable OpenLayerPool(string connectionString);

    /// <summary>Whether the opens of a model by this connection string may share a pool (D-196): false for a database that lives only while a connection is open, and for a string that asks for no pooling.</summary>
    /// <param name="connectionString">The connection string the application gave to <c>OpenObjectSpace</c>.</param>
    bool PoolsModelOpens(string connectionString);

    /// <summary>Closes the pooled connections of a database whose layer is gone (an evicted target of a resolved layer, card P1.F10.13).</summary>
    void ReleaseLayerPool(string connectionString);
}
