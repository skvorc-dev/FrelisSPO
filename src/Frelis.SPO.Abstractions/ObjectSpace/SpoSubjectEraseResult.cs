namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Result of <see cref="ISpoPersonalData.EraseSubjectAsync{T}"/> or <see cref="ISpoPersonalData.EraseSubject{T}"/> (D-94, card P1.F17.4a).
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="AlreadyErased">True when the subject was already erased before this call (nothing was changed).</param>
/// <param name="KeysDestroyed">Number of person key rows destroyed (0 when already erased or when no person key existed).</param>
/// <param name="HashStatementsRun">Number of bulk search-hash clearing statements executed.</param>
/// <param name="ErasedAtUtc">UTC timestamp when the erasure was recorded.</param>
public sealed record SpoSubjectEraseResult(
    bool AlreadyErased,
    int KeysDestroyed,
    int HashStatementsRun,
    DateTime ErasedAtUtc);
