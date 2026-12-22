using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a statement conflicts with a lock held on the same connection or through a shared cache (SQLite's
/// <c>SQLITE_LOCKED</c>): for example a table is being read while it is changed (D-86, SPO1116).
/// </summary>
/// <remarks>
/// Not a <see cref="SpoTransientLockException"/>: waiting does not help, because the lock is the caller's own, so a transaction
/// block is not run again for it. The message carries no SQL and no values; the provider's exception is the inner exception.
/// Experimental (D-64).
/// </remarks>
public sealed class SpoLockConflictException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1116";

    /// <summary>Maps a provider error to a localized FrankenSPO exception.</summary>
    /// <param name="innerException">The original provider exception, retained for local diagnostics.</param>
    public SpoLockConflictException(Exception? innerException = null)
        : base(AbstractionsMessages.LockConflict, innerException)
    {
    }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;
}
