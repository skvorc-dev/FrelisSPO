using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Data;

/// <summary>
/// A connection that runs the set-based statements of <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> (D-137, card P1.F22.1). Internal until a
/// provider outside this repository needs it; such a provider is refused the bulk call.
/// </summary>
internal interface IBulkConnection
{
    /// <summary>Runs the statements of <paramref name="command"/> in <paramref name="transaction"/>, the link deletes first; returns the rows the main statement changed.</summary>
    int ExecuteBulk(ISpoTransaction transaction, BulkCommand command);

    /// <summary>The async twin of <see cref="ExecuteBulk"/>.</summary>
    Task<int> ExecuteBulkAsync(ISpoTransaction transaction, BulkCommand command, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="ExecuteBulk"/>, and the main statement returns <see cref="BulkCommand.Returning"/> for each row it changes (card P1.F22.3:
    /// <c>RETURNING</c>, or <c>OUTPUT</c> on SQL Server), so the keys come from the statement itself and not from a read before it.
    /// </summary>
    /// <param name="transaction">The transaction the statements run in.</param>
    /// <param name="command">The command; its <see cref="BulkCommand.Returning"/> is not null.</param>
    /// <param name="keep">How many returned rows to keep; the rest are counted and dropped.</param>
    BulkOutcome ExecuteBulkReturning(ISpoTransaction transaction, BulkCommand command, int keep);

    /// <summary>The async twin of <see cref="ExecuteBulkReturning"/>.</summary>
    Task<BulkOutcome> ExecuteBulkReturningAsync(ISpoTransaction transaction, BulkCommand command, int keep, CancellationToken cancellationToken);
}
