namespace Frelis.SPO.MiddleTier.Client;

/// <summary>What became of a commit whose answer was lost (D-164, card P1.F26.10).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoCommitOutcome
{
    /// <summary>The commit happened.</summary>
    Committed,

    /// <summary>The commit did not happen.</summary>
    NotCommitted,

    /// <summary>The server had never seen the request ID; it now refuses a commit with it, so the commit definitely did not and will not happen.</summary>
    Voided,
}
