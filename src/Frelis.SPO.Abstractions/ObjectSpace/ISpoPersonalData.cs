using System.Diagnostics.CodeAnalysis;
using Frelis.SPO.Abstractions.Entities;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Operations on a person's personal data (D-93, card P1.F16.6): erasing a data subject by destroying their key.</summary>
/// <remarks>
/// Experimental (D-64). The erase workflow around it (an export, restriction and the record of the request) is step F17; this is the step that makes the
/// values unreadable. Nothing here reads or writes a protected value.
/// </remarks>
public interface ISpoPersonalData
{
    /// <summary>
    /// Destroys the keys of a data subject: every personal value written under them, in every table, reads as erased from now on, and the searchable hashes
    /// of those values are cleared.
    /// </summary>
    /// <param name="subject">A saved object of a class marked <c>[SpoDataSubject]</c> that this ObjectSpace tracks.</param>
    /// <param name="reason">Why, stored on the destroyed keys and in the record: at most 200 characters after it is cleaned, and not empty.</param>
    /// <param name="cancellationToken">Cancels the call; a cancelled call changes nothing.</param>
    /// <returns>A task that completes when the keys are destroyed and the hashes cleared, in one transaction.</returns>
    /// <remarks>
    /// <para>
    /// <c>Retain</c> fields stay readable and keep their hash; <c>[SpoPrivacy]</c> fields are untouched. The key's row stays as a tombstone with the time and the reason, so an erased value
    /// can be told from a value under an unknown key. Retired keys of the subject (left by a rotation) are destroyed with the active one. The call is
    /// idempotent: the second call changes nothing. Nothing recreates the key: a new value written for the subject gets a new key, and is not erased.
    /// Other instances of the application see the erasure after their key check interval.
    /// </para>
    /// <para>
    /// Destruction is irreversible. It needs a <b>system ObjectSpace</b> (<c>SPO1421</c> otherwise): the hashes of rows in every company must be cleared, which no
    /// user's view of the data can promise. What a database backup still holds is outside this call: a restored backup holds the keys again.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The object is new, is not a data subject, or the reason is not valid.</exception>
    Task DestroySubjectKeyAsync(SPOLiteObject subject, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Exports everything stored about a data subject in one snapshot transaction (D-94, card P1.F17.3b).
    /// </summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="options">Optional export settings (such as <see cref="SpoSubjectExportOptions.MaxRows"/>).</param>
    /// <param name="cancellationToken">Cancels the snapshot read.</param>
    /// <returns>The snapshot export; call <see cref="SpoSubjectExport.WriteJsonAsync"/> to serialize it.</returns>
    /// <remarks>
    /// Needs a system ObjectSpace scoped to one tenant and all companies (<c>SPO1421</c>), outside any running transaction (<c>SPO1476</c>).
    /// Fields denied for <see cref="SpoOperation.Read"/> by <see cref="ISpoFieldAccess"/>, confidential fields (<c>[SpoPrivacy]</c>) and
    /// export-excluded fields (<c>[SpoExportExclude]</c> / <c>ExportExclude = true</c>) are never selected or exported. Unattributed values
    /// belong to no person and are never exported.
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0027", Justification = "The stream overload requires an explicit destination and cancellation token. Existing calls stay unambiguous.")]
    Task<SpoSubjectExport> ExportSubjectAsync<T>(SpoKeyValue key, SpoSubjectExportOptions? options = null, CancellationToken cancellationToken = default)
        where T : SPOLiteObject;

    /// <summary>Synchronous twin of <see cref="ExportSubjectAsync{T}(SpoKeyValue, SpoSubjectExportOptions?, CancellationToken)"/>.</summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="options">Optional export settings.</param>
    /// <returns>The snapshot export.</returns>
    [SuppressMessage("ApiDesign", "RS0027", Justification = "The stream overload requires an explicit third argument. Existing calls stay unambiguous.")]
    SpoSubjectExport ExportSubject<T>(SpoKeyValue key, SpoSubjectExportOptions? options = null)
        where T : SPOLiteObject;

    /// <summary>Writes the versioned export directly to a stream in one snapshot transaction, including readable file content when requested.</summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="options">Export settings, or null for the defaults.</param>
    /// <param name="destination">The writable stream. It remains open.</param>
    /// <param name="cancellationToken">Cancels reading and writing the export.</param>
    /// <remarks>Requires a local system ObjectSpace scoped to one tenant and all companies. Use the resulting JSON only after this call succeeds.</remarks>
    Task ExportSubjectAsync<T>(SpoKeyValue key, SpoSubjectExportOptions? options, Stream destination, CancellationToken cancellationToken)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>Writes the versioned export directly to a stream in one snapshot transaction, including readable file content when requested.</summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="options">Export settings, or null for the defaults.</param>
    /// <param name="destination">The writable stream. It remains open.</param>
    void ExportSubject<T>(SpoKeyValue key, SpoSubjectExportOptions? options, Stream destination)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>Append-only retention policy rows and checks on a system ObjectSpace (D-94, card P1.F17.2).</summary>
    /// <remarks>Experimental (D-64). Default interface member so external implementations keep compiling.</remarks>
    ISpoRetentionPolicies Policies => throw new NotSupportedException();

    /// <summary>
    /// Permanently erases a data subject's non-retained personal data while keeping all database rows and foreign keys intact (D-94, card P1.F17.4a).
    /// </summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="reason">Why, recorded on the subject state row, destroyed keys, and the <c>PrivacyErase</c> audit entry (1..200 chars).</param>
    /// <param name="cancellationToken">Cancels the call; a cancelled call changes nothing.</param>
    /// <returns>The erasure result; calling again on an already-erased subject does nothing and returns <see cref="SpoSubjectEraseResult.AlreadyErased"/> = <c>true</c>.</returns>
    /// <remarks>
    /// <para>
    /// Experimental (D-64). Runs in one transaction: records the <c>Erased</c> state in <c>spo_subject_state</c> (overriding any restriction),
    /// destroys the person's keys (active and retired) and clears non-retained search hashes when a key provider is configured, and writes a
    /// <c>PrivacyErase</c> audit entry. Retained fields stay readable; confidential (<c>[SpoPrivacy]</c>) fields are untouched.
    /// </para>
    /// <para>
    /// Erasure is final: later commits that write a personal, non-retained field for this subject fail with <c>SPO1481</c>.
    /// ObjectSpaces that loaded plain values before erasure keep them in memory until released.
    /// Needs a system ObjectSpace scoped to one tenant and all companies (<c>SPO1421</c>).
    /// </para>
    /// </remarks>
    Task<SpoSubjectEraseResult> EraseSubjectAsync<T>(SpoKeyValue key, string reason, CancellationToken cancellationToken = default)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>Synchronous twin of <see cref="EraseSubjectAsync{T}(SpoKeyValue, string, CancellationToken)"/>.</summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="reason">Why, recorded on the subject state row, destroyed keys, and the audit entry.</param>
    /// <returns>The erasure result.</returns>
    SpoSubjectEraseResult EraseSubject<T>(SpoKeyValue key, string reason)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>
    /// Restricts processing for a data subject: reads and exports stay allowed, while commits and bulk writes touching the subject's set
    /// fail with <c>SPO1482</c> (D-94, card P1.F17.4b).
    /// </summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="reason">Why, recorded on the subject state row and the <c>PrivacyRestrict</c> audit entry (1..200 chars).</param>
    /// <param name="cancellationToken">Cancels the call; a cancelled call changes nothing.</param>
    /// <returns><c>true</c> when the restriction was recorded; <c>false</c> when the subject was already restricted.</returns>
    /// <remarks>
    /// Experimental (D-64). Needs a system ObjectSpace scoped to one tenant and all companies (<c>SPO1421</c>).
    /// Refused with <c>SPO1481</c> if the subject is already erased.
    /// </remarks>
    Task<bool> RestrictSubjectAsync<T>(SpoKeyValue key, string reason, CancellationToken cancellationToken = default)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>Synchronous twin of <see cref="RestrictSubjectAsync{T}(SpoKeyValue, string, CancellationToken)"/>.</summary>
    /// <typeparam name="T">The persistent data subject type.</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="reason">The reason recorded on the subject state and audit entry.</param>
    bool RestrictSubject<T>(SpoKeyValue key, string reason)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>
    /// Lifts an active processing restriction by deleting the subject's state row, bumping <c>state_version</c>, and writing a
    /// <c>PrivacyLift</c> audit entry (D-94, card P1.F17.4b).
    /// </summary>
    /// <typeparam name="T">A class marked <c>[SpoDataSubject]</c> (or derived from one).</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="reason">Why, recorded in the <c>PrivacyLift</c> audit entry (1..200 chars).</param>
    /// <param name="cancellationToken">Cancels the call; a cancelled call changes nothing.</param>
    /// <returns><c>true</c> when a restriction was lifted; <c>false</c> when the subject was not restricted.</returns>
    /// <remarks>Experimental (D-64). Needs a system ObjectSpace scoped to one tenant and all companies (<c>SPO1421</c>).</remarks>
    Task<bool> LiftRestrictionAsync<T>(SpoKeyValue key, string reason, CancellationToken cancellationToken = default)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>Synchronous twin of <see cref="LiftRestrictionAsync{T}(SpoKeyValue, string, CancellationToken)"/>.</summary>
    /// <typeparam name="T">The persistent data subject type.</typeparam>
    /// <param name="key">The primary key of the data subject.</param>
    /// <param name="reason">The reason recorded on the audit entry.</param>
    bool LiftRestriction<T>(SpoKeyValue key, string reason)
        where T : SPOLiteObject => throw new NotSupportedException();

    /// <summary>
    /// Opens an audited scope on a system ObjectSpace that allows writes to restricted subjects until the returned handle is disposed
    /// (D-94, card P1.F17.4b).
    /// </summary>
    /// <param name="reason">Why the restriction is overridden; recorded in the audit trail (1..200 chars).</param>
    /// <returns>A handle that ends the override when disposed.</returns>
    /// <remarks>Experimental (D-64). Refused outside a system ObjectSpace (<c>SPO1421</c>). Never overrides <c>Erased</c>.</remarks>
    IDisposable OverrideRestriction(string reason) => throw new NotSupportedException();

    /// <summary>
    /// Searches the tenant for personal-data fields whose effective retention period has elapsed (D-94, card P1.F17.5). Read-only; changes nothing.
    /// </summary>
    /// <param name="asOf">Optional UTC date to evaluate against; defaults to the model clock's current UTC date.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>The report of expired items, purposes without a period, and subjects with no personal data left.</returns>
    /// <remarks>Experimental (D-64). Needs a system ObjectSpace scoped to one tenant and all companies (<c>SPO1421</c>).</remarks>
    Task<SpoExpiredReport> FindExpiredAsync(DateOnly? asOf = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Synchronous twin of <see cref="FindExpiredAsync"/>.</summary>
    /// <param name="asOf">The UTC evaluation date, or null to use the current UTC model date.</param>
    SpoExpiredReport FindExpired(DateOnly? asOf = null) =>
        throw new NotSupportedException();

    /// <summary>
    /// Explicitly erases expired fields listed in <paramref name="items"/> by setting each field and its search hash to <c>NULL</c>,
    /// incrementing the row version, stamping modified columns, and writing one <c>PrivacyRetentionErase</c> audit entry per erased item (D-94, card P1.F17.5).
    /// Never destroys any key.
    /// </summary>
    /// <param name="items">Items from <see cref="FindExpiredAsync"/> to erase.</param>
    /// <param name="reason">Why, recorded on each <c>PrivacyRetentionErase</c> audit entry (1..200 chars).</param>
    /// <param name="batchSize">Rows per transaction batch (default 100).</param>
    /// <param name="cancellationToken">Cancels between statements/batches.</param>
    /// <returns>Counts of erased and skipped items.</returns>
    /// <remarks>Experimental (D-64). Needs a system ObjectSpace scoped to one tenant and all companies (<c>SPO1421</c>).</remarks>
    Task<SpoRetentionEraseResult> EraseExpiredAsync(IEnumerable<SpoExpiredItem> items, string reason, int batchSize = 100, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>Synchronous twin of <see cref="EraseExpiredAsync"/>.</summary>
    /// <param name="items">The reported expired items to erase.</param>
    /// <param name="reason">The reason recorded in the audit trail.</param>
    /// <param name="batchSize">The number of rows per transaction batch.</param>
    SpoRetentionEraseResult EraseExpired(IEnumerable<SpoExpiredItem> items, string reason, int batchSize = 100) =>
        throw new NotSupportedException();
}
