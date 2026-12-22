using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when a statement waited for a lock another transaction holds longer than the lock wait allows, or was not allowed to wait at all (D-86, SPO1113).</summary>
/// <remarks>Nothing of the failed statement was written. Running the work again usually succeeds. Experimental (D-64).</remarks>
public sealed class SpoLockTimeoutException : SpoTransientLockException
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1113";

    /// <summary>Maps a provider error to a localized FrankenSPO exception.</summary>
    /// <param name="innerException">The original provider exception, retained for local diagnostics.</param>
    public SpoLockTimeoutException(Exception? innerException = null)
        : this(AbstractionsMessages.LockTimeout, innerException)
    {
    }

    internal SpoLockTimeoutException(string message, Exception? innerException)
        : base(ErrorCode, message, innerException)
    {
    }
}
