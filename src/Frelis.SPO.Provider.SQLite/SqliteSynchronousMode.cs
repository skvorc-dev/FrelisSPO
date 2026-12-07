namespace Frelis.SPO.Provider.SQLite;

/// <summary>How hard SQLite works to get a commit onto the disk before it reports success (<c>PRAGMA synchronous</c>).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SqliteSynchronousMode
{
    /// <summary>The default. SQLite waits for the disk after every commit: a committed transaction survives a power loss.</summary>
    Full = 0,

    /// <summary>
    /// In WAL mode SQLite waits for the disk only at checkpoints. The file stays consistent, but a power loss or an operating-system
    /// crash can lose the most recent committed transactions. A crash of the application alone loses nothing.
    /// </summary>
    Normal = 1,
}
