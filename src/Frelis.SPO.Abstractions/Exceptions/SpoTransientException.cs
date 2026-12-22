using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when the database could not be reached or dropped the connection (D-120, SPO1260); nothing is known to be wrong with
/// the request.
/// </summary>
/// <remarks>
/// The message carries no SQL, no values and no driver text; the provider's own exception is the <see cref="Exception.InnerException"/>.
/// A transaction block with <see cref="ObjectSpace.SpoTransactionOptions.Retries"/> runs again after one of these when it happened
/// before the commit. <see cref="Phase"/> says whether the error arrived before the statement or commit was sent (card P1.F23.5). Experimental (D-64).
/// </remarks>
public sealed class SpoTransientException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1260";

    /// <summary>Maps a provider error to a localized FrankenSPO exception.</summary>
    /// <param name="innerException">The original provider exception, retained for local diagnostics.</param>
    /// <param name="phase">Whether the failure happened before sending the operation, if known.</param>
    public SpoTransientException(Exception? innerException = null, SpoTransientPhase phase = SpoTransientPhase.AfterSend)
        : base(AbstractionsMessages.TransientError, innerException) => Phase = phase;

    /// <summary>
    /// Whether the error arrived before the statement or commit was sent (<see cref="SpoTransientPhase.BeforeSend"/>: nothing of it reached the database) or
    /// when that is not known (<see cref="SpoTransientPhase.AfterSend"/>, the safe reading).
    /// </summary>
    public SpoTransientPhase Phase { get; }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;
}
