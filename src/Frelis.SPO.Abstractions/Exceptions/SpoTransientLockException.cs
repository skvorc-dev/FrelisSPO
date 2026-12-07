namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// The base of the lock errors that go away when the work is run again: a lock wait that ran out, a deadlock, a serialization
/// failure (D-86). Catch it to handle all three alike.
/// </summary>
/// <remarks>
/// The database refused the statement because of what another transaction was doing, not because of the data. The message carries
/// no SQL and no values; the provider's own exception is the <see cref="Exception.InnerException"/>. A transaction block with
/// <c>Retries</c> runs again after one of these. Experimental (D-64).
/// </remarks>
public abstract class SpoTransientLockException : Exception
{
    private protected SpoTransientLockException(string code, string message, Exception? innerException)
        : base(message, innerException) => Code = code;

    /// <summary>The stable error code, the same in every language.</summary>
    public string Code { get; }
}
