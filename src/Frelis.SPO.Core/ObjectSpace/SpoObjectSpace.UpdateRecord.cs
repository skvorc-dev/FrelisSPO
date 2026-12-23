using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.ObjectSpace;

// The run record of an update script (D-187, card P1.F9.7): it is written on the transaction of the script's ExecuteInTransaction block, so the
// script's changes and its record commit or roll back together. Only the update runner calls it, for the system table spo_update_script.
internal sealed partial class SpoObjectSpace
{
    /// <summary>True for the ObjectSpace of an update script: it works on the connection of the update and never closes it.</summary>
    internal bool LeaveConnectionOpen { get; init; }

    /// <summary>Inserts one run record inside the running block; refused outside a block and on a remote ObjectSpace.</summary>
    internal async Task InsertUpdateRecordAsync(bool async, SchemaTable table, IReadOnlyList<object?> values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(values);
        if (remote is not null)
            throw new InvalidOperationException("The run record of an update script is written on a server ObjectSpace.");
        if (block is not { } running)
            throw new InvalidOperationException("The run record of an update script is written only inside ExecuteInTransaction.");
        var nested = Enter(CallKind.Read, "UpdateRecord");
        try
        {
            ct = await BeginCommitCallAsync(nested, ct, async, "UpdateRecordAsync").ConfigureAwait(false);
            if (async)
                await connection.InsertAsync(running.Transaction, table, values, ct);
            else
                connection.Insert(running.Transaction, table, values);
        }
        catch (Exception failure) when (LockError(failure) is { } locked)
        {
            throw locked;
        }
        finally
        {
            Leave(nested);
        }
    }
}
