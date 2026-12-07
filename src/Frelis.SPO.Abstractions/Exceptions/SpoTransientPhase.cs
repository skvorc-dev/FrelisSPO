namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Where a transient connection error arrived, relative to the statement or commit that was being sent (card P1.F23.5).</summary>
/// <remarks>The retry of a whole commit depends on it: only a statement that was never sent is certain not to have run. Experimental (D-64).</remarks>
public enum SpoTransientPhase
{
    /// <summary>
    /// The error arrived before the statement or the commit was sent: the connection could not be made or was refused. Nothing of the request reached
    /// the database, so running it again cannot do anything twice.
    /// </summary>
    BeforeSend = 0,

    /// <summary>
    /// The statement may have been sent, so whether it ran is not known (a connection dropped in the middle). This is what an error is taken for when the
    /// provider cannot tell, which is always the safe reading.
    /// </summary>
    AfterSend = 1,
}
