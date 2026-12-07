namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Receives the server changes of a commit (D-80, card P1.F11.2a; experimental, D-64): the values FrankenSPO's server side set, for a
/// remote ObjectSpace to send back to its client.
/// </summary>
/// <remarks>
/// Registered with <c>SpoDataLayerOptions.UseServerChangeSink</c>; without one nothing is captured. Called once per commit that changed
/// something (or per transaction block), after the transaction committed and before <c>OnSaved</c>, <c>OnDeleted</c> and the
/// <c>Committed</c> event; never for a failed commit, never inside an open block, and not for an outer rollback. A sink that throws does
/// not undo the commit: its exception joins the other after-commit failures in <c>SpoAfterCommitException</c>. A sink must not call the
/// ObjectSpace.
/// </remarks>
public interface ISpoServerChangeSink
{
    /// <summary>The commit's server changes.</summary>
    /// <param name="changes">At least one entry.</param>
    void ServerChanged(SpoServerChanges changes);
}
