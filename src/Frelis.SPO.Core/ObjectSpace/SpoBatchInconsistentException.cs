using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// Thrown when a batch of rows failed but every one of its rows then succeeded when written alone (card P1.F6.10): the save would continue on a
/// result it cannot explain, so it stops and nothing is saved.
/// </summary>
/// <remarks>
/// The commit is undone: inside a transaction block only this commit's statements, and the block stays usable. The objects stay tracked and
/// changed, so the save can be repeated. The message names the entity and the number of rows, never SQL text or values. A database that fails
/// a batch for a reason that is not about a row (a lost connection, a deadlock) raises that error instead and never gets here.
/// </remarks>
public sealed class SpoBatchInconsistentException : Exception
{
    /// <summary>The same code in every language.</summary>
    public const string ErrorCode = "SPO1290";

    private static long count;

    internal SpoBatchInconsistentException(string entity, int rows, Exception? inner)
        : base(CoreMessages.BatchInconsistent(entity, rows), inner)
    {
        Entity = entity;
        Rows = rows;
        Interlocked.Increment(ref count);
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The class name of the rows the batch wrote.</summary>
    public string Entity { get; }

    /// <summary>How many rows the failed batch carried.</summary>
    public int Rows { get; }

    /// <summary>How often this error was raised in this process; the counter of card P1.F6.10, which the metrics of card P1.F6.11 take over.</summary>
    internal static long Count => Interlocked.Read(ref count);
}
