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
}
