namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>A data subject who has no non-null personal-data fields left in storage (D-94, card P1.F17.5).</summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="Entity">The entity CLR name.</param>
/// <param name="SubjectKey">The recorded key of the data subject.</param>
/// <param name="CompanyId">The owner company identifier, or null for a shared subject.</param>
public sealed record SpoExpiredSubject(string Entity, string SubjectKey, Guid? CompanyId);

/// <summary>
/// Read-only report produced by <see cref="ISpoPersonalData.FindExpiredAsync"/> (D-94, card P1.F17.5). Changes nothing.
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="AsOfDate">The UTC date against which expiry was evaluated.</param>
/// <param name="Items">Rows with expired non-null personal fields.</param>
/// <param name="PurposesWithoutPeriod">Declared purposes that have no effective retention period (never reported as expired).</param>
/// <param name="SubjectsWithNothingLeft">Non-erased data subjects who currently have no non-null personal fields left.</param>
public sealed record SpoExpiredReport(
    DateOnly AsOfDate,
    IReadOnlyList<SpoExpiredItem> Items,
    IReadOnlyList<string> PurposesWithoutPeriod,
    IReadOnlyList<SpoExpiredSubject> SubjectsWithNothingLeft);

/// <summary>
/// Result of <see cref="ISpoPersonalData.EraseExpiredAsync"/> (D-94, card P1.F17.5).
/// </summary>
/// <remarks>Experimental (D-64).</remarks>
/// <param name="ErasedCount">Number of items whose expired fields and search hashes were set to <c>NULL</c>. A row can contain several items.</param>
/// <param name="SkippedChangedOrNoLongerExpired">Number of items skipped because the row changed concurrently or no longer qualified under the current policy.</param>
/// <param name="SkippedRestricted">Number of items skipped because the data subject is restricted and no override is active.</param>
/// <param name="SkippedItems">The skipped items.</param>
public sealed record SpoRetentionEraseResult(
    int ErasedCount,
    int SkippedChangedOrNoLongerExpired,
    int SkippedRestricted,
    IReadOnlyList<SpoExpiredItem> SkippedItems);
