using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>Thrown when the database could not fit this transaction in with a concurrent one at its isolation level: a serialization failure, or an update conflict under a snapshot (D-86, SPO1115).</summary>
/// <remarks>Nothing of the failed statement was written. Running the work again usually succeeds. Experimental (D-64).</remarks>
public sealed class SpoSerializationException : SpoTransientLockException
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1115";

    /// <summary>Maps a provider error to a localized FrankenSPO exception.</summary>
    /// <param name="innerException">The original provider exception, retained for local diagnostics.</param>
    public SpoSerializationException(Exception? innerException = null)
        : base(ErrorCode, AbstractionsMessages.SerializationFailure, innerException)
    {
    }
}
