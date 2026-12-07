namespace Frelis.SPO.Abstractions.Audit;

/// <summary>What FrankenSPO does when a read audit row cannot be written at <see cref="SpoAuditLevel.Reads"/> (D-92, card P1.F15.1).</summary>
/// <remarks>Experimental (D-64). <see cref="Block"/> is the default so a read never succeeds unrecorded.</remarks>
public enum SpoAuditFailure
{
    /// <summary>Fail the read if its audit row cannot be written (default, fail closed).</summary>
    Block = 0,

    /// <summary>Record the audit write failure in the trace and let the read return its rows.</summary>
    Log = 1,
}
