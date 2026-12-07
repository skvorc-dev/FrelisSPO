using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Data;

/// <summary>
/// A connection that runs a raw SQL write (<c>ExecuteSql</c>, D-120 (4), card P1.F22.4): renders the parts with its dialect (every value a
/// parameter) and runs the one statement in the given transaction. Separate from <see cref="IRawReadConnection"/>, whose implementations
/// make the database refuse writes. Internal until a provider outside this repository needs it; such a provider is refused the raw write.
/// </summary>
internal interface IRawWriteConnection
{
    /// <summary>Runs the statement in <paramref name="transaction"/>; returns the rows it affected.</summary>
    int ExecuteRaw(ISpoTransaction transaction, IReadOnlyList<RawPart> parts);

    /// <summary>The async twin of <see cref="ExecuteRaw"/>.</summary>
    Task<int> ExecuteRawAsync(ISpoTransaction transaction, IReadOnlyList<RawPart> parts, CancellationToken cancellationToken);
}
