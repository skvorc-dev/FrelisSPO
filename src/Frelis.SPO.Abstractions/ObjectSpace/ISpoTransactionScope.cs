namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>What a transaction block knows about its own run; passed to the block of <c>ExecuteInTransaction</c> (D-86).</summary>
/// <remarks>
/// There is no commit and no rollback call: the block's normal end commits, an exception rolls back. FrankenSPO implements this
/// interface; an application only reads it. Experimental (D-64).
/// </remarks>
public interface ISpoTransactionScope
{
    /// <summary>Which run of the block this is, counted from 1. It is above 1 only when the block is run again by the opt-in retry.</summary>
    int Attempt { get; }

    /// <summary>
    /// The isolation level the block's transaction runs at: the level the block asked for or, without one, the level the provider
    /// reports for its transaction. Null when the block runs at the database's default and the provider does not ask the database
    /// which one that is (PostgreSQL: read committed unless the server is configured otherwise). A block inside a block has the
    /// level of the outermost one.
    /// </summary>
    SpoIsolationLevel? Isolation { get; }
}
