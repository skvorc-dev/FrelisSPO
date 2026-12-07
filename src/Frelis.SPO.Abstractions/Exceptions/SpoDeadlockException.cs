using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when the database ended this transaction to break a deadlock with another one (D-86, SPO1114).</summary>
/// <remarks>Nothing of the failed statement was written. Running the work again usually succeeds. Experimental (D-64).</remarks>
public sealed class SpoDeadlockException : SpoTransientLockException
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1114";

    internal SpoDeadlockException(Exception? innerException = null)
        : base(ErrorCode, AbstractionsMessages.Deadlock, innerException)
    {
    }
}
