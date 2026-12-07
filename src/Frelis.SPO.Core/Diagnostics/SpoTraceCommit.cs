using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.Diagnostics;

/// <summary>What <see cref="ISpoTrace.Commit"/> reports about one commit: counts, time and, for a failure, where and why. Never a key or a value.</summary>
/// <param name="Inserted">Objects inserted; zero for a failed commit.</param>
/// <param name="Updated">Objects updated.</param>
/// <param name="Deleted">Objects deleted (soft or real).</param>
/// <param name="Restored">Soft-deleted objects restored.</param>
/// <param name="Purged">Objects purged.</param>
/// <param name="Elapsed">The time from the start of the call to its end.</param>
/// <param name="FailedPhase">The phase a failed commit reached; null for a commit that was written.</param>
/// <param name="ErrorCode">FrankenSPO's stable code of the failure (for example <c>SPO1014</c>); null when the exception has none, and for success.</param>
/// <param name="ExceptionType">The type of the exception, never the exception itself: its text, or a driver's inside it, may quote a value.</param>
/// <remarks>Experimental (D-64).</remarks>
public readonly record struct SpoTraceCommit(
    int Inserted,
    int Updated,
    int Deleted,
    int Restored,
    int Purged,
    TimeSpan Elapsed,
    SpoCommitPhase? FailedPhase = null,
    string? ErrorCode = null,
    Type? ExceptionType = null);
