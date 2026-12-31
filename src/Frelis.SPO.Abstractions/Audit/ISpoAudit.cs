using System.Runtime.Versioning;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.Audit;

/// <summary>
/// Audit trail operations on an ObjectSpace: reading history, decrypting protected values, purging sealed ranges,
/// sealing and verifying the tamper-evident chain, and reconstructing or reverting historical states (D-92, cards P1.F15.10/13/11).
/// </summary>
/// <remarks>
/// Experimental (D-64). Reading requires <see cref="SpoAuditPermission.Read"/> (or a system ObjectSpace); decrypting requires
/// <see cref="SpoAuditPermission.Decrypt"/> (or a system ObjectSpace); <see cref="Purge"/>, <see cref="Seal"/>, and
/// <see cref="Verify"/> require a system ObjectSpace. An all-tenants ObjectSpace supports
/// <see cref="Query"/>, <see cref="Purge"/>, <see cref="Seal"/> and <see cref="Verify"/>. The other operations require
/// a single scope and fail with SPO1181 in an all-tenants ObjectSpace.
/// </remarks>
public interface ISpoAudit
{
    /// <summary>Reads the audit history of <paramref name="obj"/>, newest first, with stored display values.</summary>
    /// <param name="obj">The object whose history to read.</param>
    /// <param name="includeAggregated">True includes entries for owned objects. The default is false.</param>
    /// <returns>The visible entries, newest first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside the model (SPO1008), audit access was denied (SPO1385), or no audit trail is configured (SPO1386).</exception>
    [UnsupportedOSPlatform("browser")]
    IReadOnlyList<SpoAuditEntry> ForObject(SPOLiteObject obj, bool includeAggregated = false);

    /// <summary>Asynchronously reads the audit history of an object, newest first, with stored display values.</summary>
    /// <param name="obj">The object whose history to read.</param>
    /// <param name="includeAggregated">True includes entries for owned objects. The default is false.</param>
    /// <param name="cancellationToken">Cancels the audit read.</param>
    /// <returns>A task with the visible entries, newest first.</returns>
    /// <inheritdoc cref="ForObject(SPOLiteObject, bool)" path="/exception"/>
    Task<IReadOnlyList<SpoAuditEntry>> ForObjectAsync(SPOLiteObject obj, bool includeAggregated = false, CancellationToken cancellationToken = default);

    /// <summary>Starts a filtered query over audit entries.</summary>
    /// <returns>A query builder. The audit read permission is checked when the query runs.</returns>
    SpoAuditQuery Query();

    /// <summary>Reads the recorded read-audit entries for row <paramref name="key"/> of <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The registered persistent type of the row.</typeparam>
    /// <param name="key">The key of the entity row.</param>
    /// <returns>The recorded reads of the row that are visible to the caller.</returns>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside the model (SPO1008), audit access was denied (SPO1385), or read auditing is unavailable (SPO1386).</exception>
    [UnsupportedOSPlatform("browser")]
    IReadOnlyList<SpoAuditReadEntry> ReadsOf<T>(SpoKeyValue key) where T : SPOLiteObject;

    /// <summary>Asynchronously lists the recorded read-audit entries for a row.</summary>
    /// <typeparam name="T">The registered persistent type of the row.</typeparam>
    /// <param name="key">The key of the entity row.</param>
    /// <param name="cancellationToken">Cancels the audit read.</param>
    /// <returns>A task with the recorded reads of the row that are visible to the caller.</returns>
    /// <inheritdoc cref="ReadsOf{T}(SpoKeyValue)" path="/exception"/>
    Task<IReadOnlyList<SpoAuditReadEntry>> ReadsOfAsync<T>(SpoKeyValue key, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>
    /// Returns copies of <paramref name="entries"/> with protected and masked values decrypted (or marked erased when a key was destroyed),
    /// and writes one <see cref="SpoAuditKind.AuditDecrypt"/> entry for the call.
    /// </summary>
    /// <param name="entries">The entries whose protected or masked values to decrypt.</param>
    /// <returns>Copies of the entries with values decrypted where available and permitted.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is null.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">Audit decryption was denied (SPO1385), an entry is outside the caller's current visibility (SPO1385), or no audit trail is configured (SPO1386).</exception>
    [UnsupportedOSPlatform("browser")]
    IReadOnlyList<SpoAuditEntry> Decrypt(IEnumerable<SpoAuditEntry> entries);

    /// <summary>Decrypts copies of the given entries asynchronously and records the decryption.</summary>
    /// <param name="entries">The entries whose protected or masked values to decrypt.</param>
    /// <param name="cancellationToken">Cancels reading and decrypting the entries.</param>
    /// <returns>A task with copies of the entries and the permitted decrypted values.</returns>
    /// <inheritdoc cref="Decrypt(IEnumerable{SpoAuditEntry})" path="/exception"/>
    Task<IReadOnlyList<SpoAuditEntry>> DecryptAsync(IEnumerable<SpoAuditEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>
    /// Purges whole sealed ranges older than <paramref name="olderThanUtc"/> (system ObjectSpace only), writing an
    /// <see cref="SpoAuditKind.AuditPurge"/> entry and a purge seal in the same transaction.
    /// </summary>
    /// <param name="olderThanUtc">The upper age boundary in UTC.</param>
    /// <returns>The number and range of entries removed, and the audit records created if any entries were removed.</returns>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">A system ObjectSpace is required (SPO1385), or no audit trail is configured (SPO1386).</exception>
    [UnsupportedOSPlatform("browser")]
    SpoAuditPurgeResult Purge(DateTime olderThanUtc);

    /// <summary>Asynchronously purges eligible sealed ranges and records the purge in the same transaction.</summary>
    /// <param name="olderThanUtc">The upper age boundary in UTC.</param>
    /// <param name="cancellationToken">Cancels work before the purge commits.</param>
    /// <returns>A task with the purge summary.</returns>
    /// <inheritdoc cref="Purge(DateTime)" path="/exception"/>
    Task<SpoAuditPurgeResult> PurgeAsync(DateTime olderThanUtc, CancellationToken cancellationToken = default);

    /// <summary>Seals pending audit entries on demand in a system ObjectSpace.</summary>
    /// <param name="ignoreLag">True includes entries still within the configured seal lag. Use only after writes have stopped.</param>
    /// <returns>The number and range of entries sealed and the new seal number, if a seal was written.</returns>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">A system ObjectSpace is required (SPO1385), or no audit trail is configured (SPO1386).</exception>
    [UnsupportedOSPlatform("browser")]
    SpoAuditSealResult Seal(bool ignoreLag = false);

    /// <summary>Asynchronously seals pending audit entries on demand in a system ObjectSpace.</summary>
    /// <param name="ignoreLag">True includes entries still within the configured seal lag. Use only after writes have stopped.</param>
    /// <param name="cancellationToken">Cancels the seal operation.</param>
    /// <returns>A task with the sealing summary.</returns>
    /// <inheritdoc cref="Seal(bool)" path="/exception"/>
    Task<SpoAuditSealResult> SealAsync(bool ignoreLag = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies entry hashes, <c>entries_hash</c>, sequence continuity, and HMAC seal chain (system ObjectSpace only),
    /// and writes one <see cref="SpoAuditKind.AuditVerify"/> entry with the summary.
    /// </summary>
    /// <param name="fromUtc">The inclusive lower bound in UTC for seal timestamps in entry-level verification, or null for no lower bound.</param>
    /// <param name="toUtc">The inclusive upper bound in UTC for seal timestamps in entry-level verification, or null for no upper bound.</param>
    /// <returns>The verification report, including detected issues and counts.</returns>
    /// <remarks>The date window limits which sealed ranges have their entries checked. The seal chain is still checked across the full log.</remarks>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">A system ObjectSpace is required (SPO1385), or no audit trail is configured (SPO1386).</exception>
    [UnsupportedOSPlatform("browser")]
    SpoAuditVerifyReport Verify(DateTime? fromUtc = null, DateTime? toUtc = null);

    /// <summary>Asynchronously verifies the audit log and records the result in a system ObjectSpace.</summary>
    /// <param name="fromUtc">The inclusive lower bound in UTC for seal timestamps in entry-level verification, or null for no lower bound.</param>
    /// <param name="toUtc">The inclusive upper bound in UTC for seal timestamps in entry-level verification, or null for no upper bound.</param>
    /// <param name="cancellationToken">Cancels the verification.</param>
    /// <returns>A task with the verification report.</returns>
    /// <inheritdoc cref="Verify(DateTime?, DateTime?)" path="/exception|/remarks"/>
    Task<SpoAuditVerifyReport> VerifyAsync(DateTime? fromUtc = null, DateTime? toUtc = null, CancellationToken cancellationToken = default);

    /// <summary>Reconstructs the state of <paramref name="obj"/> at <paramref name="atUtc"/> from its stored row and value history.</summary>
    /// <typeparam name="T">The type of the persistent object.</typeparam>
    /// <param name="obj">The saved object loaded in this ObjectSpace. Otherwise the call reports SPO1012.</param>
    /// <param name="atUtc">The point in time to reconstruct, in UTC.</param>
    /// <returns>The reconstructed state, or null if the row is unavailable or had not yet been created.</returns>
    /// <remarks>Pending field edits stay on the tracked object and are excluded from the snapshot.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The object is untracked or its new row has yet to be written (SPO1012), audit access was denied (SPO1385), no audit trail is configured (SPO1386), or value history is incomplete (SPO1388).</exception>
    [UnsupportedOSPlatform("browser")]
    SpoAuditSnapshot<T>? GetStateAt<T>(T obj, DateTime atUtc) where T : SPOLiteObject;

    /// <summary>Asynchronously reconstructs an object's state from its value history.</summary>
    /// <typeparam name="T">The type of the persistent object.</typeparam>
    /// <inheritdoc cref="GetStateAt{T}(T, DateTime)" path="/returns|/exception"/>
    /// <param name="obj">The saved object loaded in this ObjectSpace. Otherwise the call reports SPO1012.</param>
    /// <param name="atUtc">The point in time to reconstruct, in UTC.</param>
    /// <param name="cancellationToken">Cancels the audit read.</param>
    /// <remarks>Pending field edits stay on the tracked object and are excluded from the snapshot.</remarks>
    Task<SpoAuditSnapshot<T>?> GetStateAtAsync<T>(T obj, DateTime atUtc, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>
    /// Applies the old values of an <see cref="SpoAuditKind.Update"/> commit (<paramref name="transactionId"/>) onto the live tracked
    /// <paramref name="obj"/> so the next commit saves it as <see cref="SpoAuditKind.Revert"/> through normal hooks and gates.
    /// </summary>
    /// <typeparam name="T">The type of the persistent object.</typeparam>
    /// <param name="obj">The tracked object to revert.</param>
    /// <param name="transactionId">The earlier update's transaction ID.</param>
    /// <param name="force">True allows overwriting overlapping pending edits or later committed changes. The default is false.</param>
    /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The object is untracked (SPO1012), its type is outside the model (SPO1008), access was denied (SPO1385), no audit trail is configured (SPO1386), value history is incomplete (SPO1388), or the update cannot be reverted (SPO1389).</exception>
    [UnsupportedOSPlatform("browser")]
    void Revert<T>(T obj, Guid transactionId, bool force = false) where T : SPOLiteObject;

    /// <summary>Asynchronously stages a tracked revert for the next commit.</summary>
    /// <typeparam name="T">The type of the persistent object.</typeparam>
    /// <param name="obj">The tracked object to revert.</param>
    /// <param name="transactionId">The earlier update's transaction ID.</param>
    /// <param name="force">True allows overwriting overlapping pending edits or later committed changes. The default is false.</param>
    /// <param name="cancellationToken">Cancels reading and staging the requested revert.</param>
    /// <remarks>Unusable previous values or overlapping changes can prevent a revert (SPO1389).</remarks>
    /// <inheritdoc cref="Revert{T}(T, Guid, bool)" path="/exception"/>
    Task RevertAsync<T>(T obj, Guid transactionId, bool force = false, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>
    /// Enqueues a custom application audit entry (<see cref="SpoAuditKind.Custom"/>) to be written atomically with the ObjectSpace's next
    /// <c>CommitChanges</c>, sharing its transaction id (D-92, card P1.F15.15). Cleared on <c>Rollback</c>.
    /// </summary>
    /// <param name="code">Stable event code: 1–128 ASCII letters, digits, dots (<c>.</c>), or hyphens (<c>-</c>).</param>
    /// <param name="message">Optional readable message (control characters removed, capped to fit the reason column; must not contain personal data).</param>
    /// <param name="about">Optional model entity this event is about (recorded by entity ID and key).</param>
    /// <exception cref="ArgumentException"><paramref name="code"/> is empty, too long or contains an unsupported character.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type of <paramref name="about"/> is outside the model (SPO1008), or no audit trail is configured (SPO1386).</exception>
    void Stage(string code, string? message = null, SPOLiteObject? about = null);

    /// <summary>
    /// Writes a custom application audit entry (<see cref="SpoAuditKind.Custom"/>) immediately in its own short transaction
    /// (or joins an active <c>ExecuteInTransaction</c> block) (D-92, card P1.F15.15).
    /// </summary>
    /// <param name="code">Stable event code: 1–128 ASCII letters, digits, dots (<c>.</c>), or hyphens (<c>-</c>).</param>
    /// <param name="message">Optional readable message (control characters removed, capped to fit the reason column; must not contain personal data).</param>
    /// <param name="about">Optional model entity this event is about (recorded by entity ID and key).</param>
    /// <inheritdoc cref="Stage(string, string, SPOLiteObject)" path="/exception"/>
    [UnsupportedOSPlatform("browser")]
    void WriteNow(string code, string? message = null, SPOLiteObject? about = null);

    /// <summary>Asynchronously writes a custom audit entry immediately, joining an active transaction block if present.</summary>
    /// <param name="code">Stable event code: 1–128 ASCII letters, digits, dots (<c>.</c>), or hyphens (<c>-</c>).</param>
    /// <param name="message">Optional readable message (control characters removed, capped to fit the reason column; must not contain personal data).</param>
    /// <param name="about">Optional model entity this event is about (recorded by entity ID and key).</param>
    /// <param name="cancellationToken">Cancels the audit write.</param>
    /// <inheritdoc cref="WriteNow(string, string, SPOLiteObject)" path="/exception"/>
    Task WriteNowAsync(string code, string? message = null, SPOLiteObject? about = null, CancellationToken cancellationToken = default);

    /// <summary>Writes one authentication or user-administration audit event using a system ObjectSpace.</summary>
    /// <param name="kind">A built-in authentication or user-administration event.</param>
    /// <param name="about">An optional user or settings object. The event records only its entity and key.</param>
    /// <param name="cancellationToken">Cancels the write before the audit transaction commits.</param>
    /// <remarks>The call returns without writing when auditing is disabled. The operation has no message or credential payload.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is outside the supported authentication and user-administration events.</exception>
    /// <exception cref="ArgumentException">With auditing enabled, <paramref name="about"/> is outside the model or is not a security entity with a Guid key.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">A system ObjectSpace is required (SPO1385).</exception>
    /// <exception cref="NotSupportedException">This audit implementation does not support authentication and user-administration events.</exception>
    Task WriteSecurityEventAsync(SpoAuditKind kind, SPOLiteObject? about = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Stages a user-administration event to be written in the same transaction as the triggering entity.</summary>
    /// <param name="kind">A built-in user-administration event.</param>
    /// <param name="trigger">The security entity being saved or deleted in this hook.</param>
    /// <param name="about">The entity and key the audit entry identifies. Defaults to the triggering entity.</param>
    /// <remarks>Call from a local saving or deleting hook. Discarded changes and failed commits produce no event.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="trigger"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is outside the supported user-administration events.</exception>
    /// <exception cref="ArgumentException">With auditing enabled, the event subject is outside the model or is not a security entity with a Guid key.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The trigger is untracked (SPO1012), or audit staging requires a tracked security entity in a local saving or deleting hook (SPO1385).</exception>
    /// <exception cref="NotSupportedException">This audit implementation does not support staging user-administration events.</exception>
    void StageSecurityEvent(SpoAuditKind kind, SPOLiteObject trigger, SPOLiteObject? about = null) =>
        throw new NotSupportedException();
}
