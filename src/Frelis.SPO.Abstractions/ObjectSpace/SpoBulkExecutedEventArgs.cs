using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Raised once for each <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> call that ran: the class, the operation and how many rows it changed (D-137, card P1.F22.3).</summary>
/// <remarks>Observe only, with the rules of <see cref="ISpoObjectSpace.ObjectSaved"/>. Inside a transaction block it is raised when the statement ran; the block may still roll it back. Experimental (D-64).</remarks>
public sealed class SpoBulkExecutedEventArgs : EventArgs
{
    internal SpoBulkExecutedEventArgs(EntityMetadata type, SpoWriteOperation operation, int rowsAffected)
    {
        Type = type;
        Operation = operation;
        RowsAffected = rowsAffected;
    }

    /// <summary>The class whose rows the call changed.</summary>
    public EntityMetadata Type { get; }

    /// <summary><see cref="SpoWriteOperation.Update"/>, <see cref="SpoWriteOperation.Delete"/> (also the soft delete) or <see cref="SpoWriteOperation.Purge"/>.</summary>
    public SpoWriteOperation Operation { get; }

    /// <summary>The number of rows the statement changed.</summary>
    public int RowsAffected { get; }
}
