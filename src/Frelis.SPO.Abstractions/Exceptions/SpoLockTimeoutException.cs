using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when a statement waited for a lock another transaction holds longer than the lock wait allows, or was not allowed to wait at all (D-86, SPO1113).</summary>
/// <remarks>Nothing of the failed statement was written. Running the work again usually succeeds. Experimental (D-64).</remarks>
public sealed class SpoLockTimeoutException : SpoTransientLockException
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1113";

    internal SpoLockTimeoutException(Exception? innerException = null)
        : base(ErrorCode, AbstractionsMessages.LockTimeout, innerException)
    {
    }
}
