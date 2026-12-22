using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when the database ended this transaction to break a deadlock with another one (D-86, SPO1114).</summary>
/// <remarks>Nothing of the failed statement was written. Running the work again usually succeeds. Experimental (D-64).</remarks>
public sealed class SpoDeadlockException : SpoTransientLockException
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1114";

    /// <summary>Maps a provider error to a localized FrankenSPO exception.</summary>
    /// <param name="innerException">The original provider exception, retained for local diagnostics.</param>
    public SpoDeadlockException(Exception? innerException = null)
        : base(ErrorCode, AbstractionsMessages.Deadlock, innerException)
    {
    }
}
