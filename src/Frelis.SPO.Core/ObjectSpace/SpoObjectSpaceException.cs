using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>Thrown when the ObjectSpace is used wrongly.</summary>
/// <remarks>
/// The message names the entity only, never SQL text, keys or values. A code that is about one row puts that row's key in
/// <see cref="Key"/> instead (SPO1011, SPO1021, SPO1069, SPO1070, SPO1071).
/// </remarks>
public sealed class SpoObjectSpaceException : Exception
{
    internal EntityMetadata? NumberAdministrationEntity { get; init; }

    // Set when the refusal is about a row that brings its number. Its company can be unknown, which is not the current company.
    internal bool NumberAdministrationOfRow { get; init; }

    internal Guid? NumberAdministrationCompany { get; init; }

    /// <summary>The entity type is not part of the model (or cannot be created or keyed).</summary>
    public const string EntityNotInModel = "SPO1008";

    // SPO1009 (an update affected no row) is retired since S-10: that case is SpoConcurrencyException (SPO1017).

    /// <summary>The source is deleted.</summary>
    public const string CloneSourceRefused = "SPO1634";

    /// <summary>A clone needs a valid application-assigned key from the key factory.</summary>
    public const string CloneKeyRequired = "SPO1635";

    /// <summary>A new file has the id of a stored file; its content is not written.</summary>
    public const string FileIdTaken = "SPO1645";

    /// <summary>A call was made while another call on the same ObjectSpace was running.</summary>
    public const string ConcurrentUse = "SPO1010";

    // SPO1011 (a save interceptor changed a key) is retired since P1.F5.8: the interceptor is gone, and an Id is guarded by its setter.

    /// <summary>A string key is null or empty, so it cannot identify a row; the application assigns every non-Guid key (KEY-01). The same code in every language.</summary>
    public const string KeyRequired = "SPO1065";

    /// <summary>
    /// The application tried to give the <c>Id</c> of a class whose key the database generates (<c>[SpoDatabaseKey]</c>, D-135):
    /// <c>CreateObject(key)</c>, or setting the <c>Id</c> of a new object. Experimental (D-64).
    /// </summary>
    public const string GeneratedKeyAssigned = "SPO1495";

    /// <summary>
    /// A new object of a class whose key the database generates was asked for in a nested ObjectSpace (D-135).
    /// Create it in a root ObjectSpace. Experimental (D-64).
    /// </summary>
    public const string KeyPendingNotSupported = "SPO1498";

    /// <summary>
    /// The database gave a new row a key under which this ObjectSpace already tracks an object (D-135): the key of a row that is gone
    /// and was handed out again. Nothing was written. Refresh or use a new ObjectSpace. Experimental (D-64).
    /// </summary>
    public const string GeneratedKeyAlreadyTracked = "SPO1499";

    /// <summary>
    /// New objects refer to each other in a cycle of references that cannot be null, and the database generates a key one of them needs
    /// (D-135): no order of inserts gives every key in time. Nothing was written. Make one reference of the cycle optional, or save in
    /// two steps. Experimental (D-64).
    /// </summary>
    public const string KeyPendingCycle = "SPO1500";

    /// <summary>
    /// A commit needs the key of a new object that it does not insert in time (D-135): the object is excluded, deleted again or new in
    /// another ObjectSpace, or the key is needed in front of the inserts, by a protected value whose data subject it leads to.
    /// Nothing was written. Save the new object first. Experimental (D-64).
    /// </summary>
    public const string KeyPendingTargetNotSaved = "SPO1501";

    /// <summary>A call that needs a tracked object (<c>Delete</c>, the state readers) got one this ObjectSpace does not track.</summary>
    public const string NotTracked = "SPO1012";

    /// <summary>The ObjectSpace was discarded after a save whose outcome is unknown (<c>SPO1014</c>); open a new one.</summary>
    public const string Discarded = "SPO1015";

    /// <summary>Row missing: an update or delete of an entity without versioning changed no row, because the row was deleted since it was read; nothing was saved and the object stays tracked.</summary>
    /// <remarks>Without a version this is the only concurrency check (D-110). <see cref="Key"/> is the missing row's key.</remarks>
    public const string RowMissing = "SPO1021";

    // SPO1034 (an inverse reference found more than one row) is retired with the inverse-reference attribute (D-83, D-109); never reused.

    /// <summary><c>LoadDelayed</c> or <c>LoadDelayedAsync</c> named a property that is not a delayed property of the entity (card P1.F5e.1).</summary>
    public const string NotDelayed = "SPO1451";

    /// <summary>An alias (card P1.F5e.2a) was used where only a condition works: <c>OrderBy</c>, <c>Select</c>, <c>GroupBy</c>, an aggregate or a comparison with a value. Nothing ran.</summary>
    public const string AliasNotSupportedHere = "SPO1456";

    /// <summary>The condition of an alias cannot be translated for the provider or for this use (card P1.F5e.2a); it is never evaluated on the client. Nothing ran.</summary>
    public const string AliasNotTranslated = "SPO1458";

    /// <summary>The entity passed to <c>Load</c> or <c>LoadAsync</c> is not tracked by this ObjectSpace.</summary>
    public const string LoadNotTracked = "SPO1035";

    /// <summary>The <c>Id</c> of a saved object was changed; an <c>Id</c> never changes after the first commit, and nothing was saved (D-110).</summary>
    /// <remarks><see cref="Key"/> is the key the object was saved with.</remarks>
    public const string IdImmutable = "SPO1069";

    /// <summary>The <c>Id</c> of a new object was changed after a tracked object linked to it, and that link still holds the old <c>Id</c>; nothing was saved (D-110).</summary>
    /// <remarks><see cref="Key"/> is the old key, the one the link still holds. Set the <c>Id</c> before linking.</remarks>
    public const string IdLinked = "SPO1070";

    /// <summary>A new object has the <c>Id</c> of a soft-deleted row, so it cannot be inserted; nothing was saved (D-110).</summary>
    /// <remarks><see cref="Key"/> names the deleted row; the inner exception is the database's unique violation.</remarks>
    public const string IdHeldByDeletedRow = "SPO1071";

    /// <summary>The saving hooks kept changing other objects: after the last allowed pass some hooks still had to run again; nothing was saved (D-78).</summary>
    public const string SavingPassLimit = "SPO1080";

    /// <summary>A system field that only FrankenSPO sets was changed through its setter: <c>IsDeleted</c>, <c>DeletedAt</c> or <c>DeletedBy</c> without <c>Delete</c>, or <c>CreatedAt</c> or <c>CreatedBy</c> of a saved object; nothing was saved (D-110).</summary>
    /// <remarks><see cref="Key"/> is the object's key; the message names the property. Set the value back, or use <c>Delete</c> to soft-delete.</remarks>
    public const string SystemFieldChanged = "SPO1083";

    /// <summary>A sync commit met an entity that overrides only the async form of a saving hook; nothing was saved and no hook of that pass ran (D-78).</summary>
    /// <remarks>Override the sync form too (build warning SPO0044), or commit with the async method.</remarks>
    public const string AsyncOnlyHook = "SPO1082";

    /// <summary>A hook or an event handler called its own ObjectSpace in a way the running hook may not: a commit or a dispose from any hook, a change from <c>OnSavingServer</c>, any call from a load hook (D-123).</summary>
    /// <remarks>The call did nothing. Inside a commit the exception ends the commit unless the hook catches it; nothing is written then.</remarks>
    public const string HookCallRefused = "SPO1085";

    /// <summary>An <c>OnSavingServer</c> hook changed an object other than its own; the saving hooks never saw that change, so the transaction was rolled back and nothing was saved (D-123).</summary>
    public const string ServerHookChangedOther = "SPO1086";

    /// <summary><c>Query&lt;T&gt;()</c> was called with a type that is not a queryable type of this model (neither an entity nor a view of the model); the message names the type only.</summary>
    /// <remarks>Raised at the call, not when the query runs.</remarks>
    public const string NotQueryable = "SPO1088";

    /// <summary>A write operation (<c>CreateObject</c>, <c>ExecuteUpdate</c>, <c>ExecuteDelete</c> or a raw write naming the view) was attempted on a read-only view (card P1.F19.3).</summary>
    /// <remarks>A view is read-only and cannot be created, updated or deleted; nothing was written.</remarks>
    public const string ViewReadOnly = "SPO1390";

    /// <summary><c>GetObject</c> was called with an object that was never saved: one made with <c>new</c>, or one that is still new in its own ObjectSpace. It has no row to read.</summary>
    public const string NotSaved = "SPO1090";

    /// <summary>A sync call that touches the database was made in a browser host, where it cannot run; the message names the async form (D-81).</summary>
    /// <remarks>Nothing was read or written. The build warns about such a call in a browser project (CA1416).</remarks>
    public const string SyncCallInBrowser = "SPO1091";

    /// <summary><c>ReloadObject</c> found no row for the object: it was deleted since it was read, or soft-deleted and so not visible. The object's changes were dropped and it left the ObjectSpace.</summary>
    /// <remarks><see cref="Key"/> is the key of the missing row. The read came first: a cancelled or failed read changes nothing.</remarks>
    public const string ReloadRowGone = "SPO1092";

    /// <summary><c>ReloadObject</c> was called with a new object that was never committed: there is no row to read. The object stays tracked as new.</summary>
    public const string ReloadNewObject = "SPO1093";

    /// <summary><c>Restore</c> or <c>Purge</c> was called with an object that is not deleted: <c>Restore</c> needs an object loaded as soft-deleted, <c>Purge</c> one that is soft-deleted or marked for delete.</summary>
    /// <remarks>Nothing was marked. To purge a live object, call <c>Delete</c> first.</remarks>
    public const string NotDeleted = "SPO1094";

    /// <summary>A transaction block was given an option that only the outermost block of a transaction FrankenSPO opens may set: a block inside a block, or an ObjectSpace in the application's own transaction (D-86).</summary>
    /// <remarks>The block did not run and nothing was opened or written. The message names the option.</remarks>
    public const string TransactionOptionRefused = "SPO1111";

    /// <summary><c>GetForUpdate</c> was called where no transaction is open: outside a block of <c>ExecuteInTransaction</c> and outside <c>OnSavingServer</c> (D-86).</summary>
    /// <remarks>Nothing was read or locked: a lock taken there would be released before the call returns.</remarks>
    public const string LockOutsideTransaction = "SPO1112";

    /// <summary>A transaction block with <c>Retries</c> was started on an ObjectSpace that has unsaved changes (D-86).</summary>
    /// <remarks>
    /// A retry discards the unsaved changes of the ObjectSpace before the block runs again, so changes made before the block would
    /// be lost. The block did not run and no transaction opened. Commit or roll back first, or make the changes inside the block.
    /// </remarks>
    public const string RetriesNeedCleanObjectSpace = "SPO1117";

    /// <summary>
    /// A sequential number was set or changed by the application (D-87): only a save assigns it, and an assigned number never
    /// changes. Nothing was saved. Setting the value back to what it was is not a change.
    /// </summary>
    public const string SequentialNumberChanged = "SPO1124";

    /// <summary>A series field of a sequential number was changed after the number was assigned (D-87). Nothing was saved.</summary>
    public const string SequentialSeriesChanged = "SPO1125";

    /// <summary>
    /// <c>SetNextNumber</c> changed nothing (D-87): a stored row of the series already has that number or a higher one, or the
    /// counter of the series is already at or past it. A counter only moves upward.
    /// </summary>
    public const string SequentialSeriesPast = "SPO1127";

    /// <summary>
    /// A query, count, aggregate or existence probe on a tenant table without the row scope of an ObjectSpace (D-88, card P1.F10.4):
    /// for example a raw <c>ISpoConnection.Query</c> on a table in tenant mode. Nothing ran. Only an ObjectSpace adds the scope, so
    /// a statement can never read across tenants by omission. The message names the table.
    /// </summary>
    public const string UnscopedStatement = "SPO1153";

    /// <summary>
    /// A save wrote a <c>[SpoGdpr]</c> value of an object that has no data subject (D-93, card P1.F16.4): the reference on the path to the person is
    /// empty, and the model keeps <c>SubjectRequired</c> on (the default). Raised before any statement; nothing was written. The message names the class
    /// and the property. Mark the value <c>Retain</c>, set the reference, or turn the requirement off with <c>UsePersonalData</c>.
    /// </summary>
    public const string SubjectMissing = "SPO1335";

    /// <summary>
    /// A personal-data operation (<c>PersonalData.DestroySubjectKeyAsync</c>, <c>PersonalData.ExportSubjectAsync</c>) was called on an ObjectSpace
    /// that is not a system ObjectSpace, on one limited to some companies, or on one without a single tenant (D-93, card P1.F16.6, P1.F17.3a): the
    /// operation must reach every company of one tenant, which a user's view cannot promise. Nothing was changed. The same code in every language.
    /// </summary>
    public const string PersonalDataNeedsSystemSpace = "SPO1421";

    /// <summary>
    /// No row exists for the requested data subject in this tenant (card P1.F17.3a). The message names the entity only, never the key or any value.
    /// </summary>
    public const string SubjectNotFound = "SPO1474";

    /// <summary>
    /// A data-subject export exceeded the configured <c>MaxRows</c> limit (card P1.F17.3a). Nothing was written. Raise <c>MaxRows</c> or narrow the model.
    /// </summary>
    public const string SubjectExportTooLarge = "SPO1475";

    /// <summary>File content was requested from the handle form of a subject export. Use the stream overload.</summary>
    public const string SubjectExportNeedsStream = "SPO1483";

    /// <summary>The readable file content of the subject exceeded the export's byte budget.</summary>
    public const string SubjectExportFileLimit = "SPO1484";

    /// <summary>
    /// A data-subject export was called inside a running <c>ExecuteInTransaction</c> block or an application transaction (card P1.F17.3a): it must
    /// open its own snapshot transaction so every table and key is read at one point in time.
    /// </summary>
    public const string SubjectExportNeedsOwnTransaction = "SPO1476";

    /// <summary>
    /// <c>GetTenantOf</c> on an ObjectSpace that has no tenant (card P1.F10.4b, D-88): its model is not in tenant mode, or it is a
    /// system ObjectSpace, which has no tenant. The message names no value.
    /// </summary>
    public const string NoTenant = "SPO1155";

    /// <summary>
    /// <c>SetCompanyOf</c> with a company that is not one of the ObjectSpace's active companies (card P1.F10.5a-2, D-88). Nothing was
    /// changed. The message names the class, not the company.
    /// </summary>
    public const string CompanyNotActive = "SPO1160";

    /// <summary>
    /// <c>GetCompanyOf</c> or <c>SetCompanyOf</c> on an object whose class is not company-owned, or on an ObjectSpace of a model without
    /// company mode (card P1.F10.5a-2). The message names the class.
    /// </summary>
    public const string NotCompanyOwned = "SPO1161";

    /// <summary>
    /// <c>SetCompanyOf</c> on a saved row (card P1.F10.5a-2): moving a saved row to another company is card P1.F10.5b. Temporary; nothing
    /// was changed.
    /// </summary>
    internal const string CompanyOfSavedRow = "SPO1162";

    /// <summary>
    /// <c>SetCompanyOf</c> on an owned row, an aggregated child whose owner is set (card P1.F10.5a-2): it takes its owner's company.
    /// Nothing was changed. The message names the class.
    /// </summary>
    public const string CompanyOfOwnedRow = "SPO1163";

    /// <summary>
    /// A query filter of the data layer (<see cref="Frelis.SPO.Abstractions.ObjectSpace.ISpoQueryFilter"/>, card P1.F10.7) answered for one
    /// entity type with a filter built for another: its fields would be matched by name against the wrong table. Nothing ran. The message
    /// names the filter's class and both entity types.
    /// </summary>
    public const string QueryFilterEntityMismatch = "SPO1164";

    /// <summary>
    /// <c>IgnoreFilter</c> names a global query filter the class does not declare (card P1.F10.7b, D-128). Nothing ran. The message names
    /// the class and the name the query gave.
    /// </summary>
    public const string GlobalFilterUnknown = "SPO1165";

    /// <summary>
    /// <c>IgnoreFilter</c> names a global query filter declared without <c>CanIgnore = true</c> (card P1.F10.7b, D-128). Nothing ran. The
    /// message names the class and the filter.
    /// </summary>
    public const string GlobalFilterNotIgnorable = "SPO1166";

    /// <summary>
    /// A field access of the data layer (<see cref="Frelis.SPO.Abstractions.ObjectSpace.ISpoFieldAccess"/>, card P1.F10.9) denies a field
    /// that is always granted: the key, the version or a system field, or the read of a property whose getter the generator does not
    /// implement (a hand-written getter or a reference). Nothing ran. The message names the class and the property.
    /// </summary>
    public const string FieldAccessRequired = "SPO1170";

    /// <summary>
    /// The all-tenants system ObjectSpace (<see cref="Frelis.SPO.Abstractions.ObjectSpace.SpoTenantScope.AllTenants"/>, card P1.F10.10) is
    /// read-only and holds no objects: a query of entities, <c>GetObjectByKey</c>, a lazy load, <c>CreateObject</c>, <c>CommitChanges</c>
    /// and any other write were refused. Nothing ran. Use a projection (<c>Select</c>) or an aggregate.
    /// </summary>
    public const string AllTenantsReadOnly = "SPO1172";

    internal static SpoObjectSpaceException AllTenantsReadOnlyError() => new(AllTenantsReadOnly, Resources.CoreMessages.ObjectSpaceAllTenantsReadOnly);

    /// <summary>
    /// An administrative number call (<c>SetNextNumber</c>, <c>CheckNumbers</c>, or a commit with supplied numbers inside
    /// <c>AcceptSuppliedNumbers</c>, card P1.F10.11) of an ObjectSpace that is not a system ObjectSpace, in a model with tenant mode,
    /// company mode or a write gate, was not allowed by every write gate (<c>ISpoWriteGate.CheckAdministration</c>), or there is no gate.
    /// Nothing was changed. The message names the class.
    /// </summary>
    public const string NumberAdministrationDenied = "SPO1176";

    /// <summary>
    /// <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> (card P1.F22.1) was refused before any SQL ran: for a set of rows the class has hooks, the
    /// ObjectSpace has a write gate or field access that cannot answer for a set, an <c>ExecuteDelete</c> would leave owned objects behind,
    /// or the provider runs no bulk statements. The message names the class and the reason. Nothing was changed.
    /// </summary>
    public const string BulkRefused = "SPO1177";

    /// <summary>
    /// <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> (card P1.F22.3) matched more rows than the data layer's <c>BulkAuditRowLimit</c> (default
    /// 10 000). The statement was rolled back; nothing changed. The message says how many rows matched and the limit.
    /// </summary>
    public const string BulkRowLimit = "SPO1178";

    /// <summary>
    /// A raw SQL read (<c>SqlQuery</c>, card P1.F21.1) was malformed before it ran: a named parameter the text uses has no value, a value the text
    /// does not use, a parameter of a type that has no stored form, or a model class or property that does not exist. Nothing ran. The message
    /// names the problem, never the SQL text or a value.
    /// </summary>
    public const string RawSqlInvalid = "SPO1179";

    /// <summary>
    /// A raw SQL read was refused because it would go around what the model enforces: tenant mode, company mode, a registered query filter, a
    /// named global filter or field access (card P1.F21.1; step F21 card 3a adds the explicit acceptance). Nothing ran.
    /// </summary>
    public const string RawSqlRefused = "SPO1180";

    /// <summary>
    /// The result of a raw SQL read does not fit the requested type: the type is not a supported scalar, the statement returns another number of
    /// columns than one, or a NULL meets a type that cannot hold it (card P1.F21.1). The message names the type or the problem, never a value.
    /// </summary>
    public const string RawSqlResult = "SPO1181";

    /// <summary>
    /// A set of server changes names an entity or a field this model does not have: the two sides run different models (card P1.F11.2b).
    /// Nothing was applied. The message names the entity ID or the field number, never a value.
    /// </summary>
    public const string ServerChangesUnknown = "SPO1182";

    /// <summary>
    /// A query orders a text column with a culture comparer (<c>OrderBy(x =&gt; x.Name, StringComparer.Create(culture, ignoreCase))</c>,
    /// card P1.F18.12, D-154) on a provider without FrankenSPO collations (a provider of the application; SQLite, PostgreSQL and SQL Server have them since card P1.F18.20): the order would not be the culture's, and
    /// it is never sorted on the client, so the query is refused before any SQL runs. The message names the column and the culture.
    /// </summary>
    public const string OrderingCollationNotSupported = "SPO1235";

    /// <summary>
    /// A query orders a text column with a culture comparer whose collation the model does not declare (card P1.F18.12, D-154): no
    /// <c>[SpoCollation]</c> of the model names that culture with that case rule (<c>unicode</c>, the invariant culture's order, is always
    /// declared on SQLite and SQL Server unless the process runs with invariant globalization; PostgreSQL has only declared ones). Only
    /// declared collations are on the connections or in the schema, so the
    /// query is refused before any SQL runs. The message names the column and the culture (a culture whose name is not a plain culture
    /// name, such as a sort variant, shows as <c>?</c>).
    /// </summary>
    public const string OrderingCollationNotDeclared = "SPO1236";

    /// <summary>
    /// A row of a hierarchy's root table names a class in its type column that the model does not know (D-84, card P1.F2b.5): on a query and
    /// on a read by key alike, the row is never loaded as another class and never skipped. The message names the table; the key is the row's.
    /// </summary>
    public const string UnknownStoredType = "SPO1188";

    /// <summary>
    /// A query names a type in <c>OfType&lt;T&gt;()</c> or in <c>x is T</c> that is no class of the queried class's hierarchy (D-84, card
    /// P1.F2b.7): another class of the model, a class outside it, or an interface no class of the hierarchy shares. Thrown when the query
    /// is translated; nothing ran. A class of the same hierarchy outside the queried class's chain is not an error: it matches no row.
    /// The message names the type and the queried class.
    /// </summary>
    public const string TypeNotInHierarchy = "SPO1189";

    /// <summary>
    /// <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> names a class of a persistent hierarchy (D-84, card P1.F2b.8): a statement over its table
    /// would not respect the type column and the other classes' tables, so it is refused before any SQL runs (fail closed until card
    /// P1.F2b.10). The message names the class. Nothing was changed.
    /// </summary>
    public const string BulkOnHierarchy = "SPO1190";

    /// <summary>
    /// A reference declared as a class of a hierarchy holds the key of a row of another class of that hierarchy (D-84, card P1.F2b.8): the
    /// data is inconsistent. Thrown when the reference is loaded (lazy, batched, <c>Include</c> or <c>Load</c>); the object is never loaded
    /// as the wrong class and the reference is never read as null. The message names the reference, its declared class and the stored
    /// class; <see cref="SpoObjectSpaceException.Key"/> is the stored key.
    /// </summary>
    public const string ReferenceTypeMismatch = "SPO1191";

    /// <summary>A member that cannot run on a remote ObjectSpace (a lock, a transaction, raw SQL, a bulk statement, a purge, a join): refused before anything is sent (D-164).</summary>
    /// <remarks>Internal until the client package makes it public (card P1.F26.10), so this card changes no public API.</remarks>
    internal const string RemoteRefused = "SPO1216";

    /// <summary>A remote member whose route is built by a later card of step F26; temporary, never shipped in a release.</summary>
    internal const string RemoteNotYet = "SPO1217";

    /// <summary>
    /// A member a nested ObjectSpace cannot run: it never writes to the database, never assigns numbers and never opens a transaction block or a lock
    /// (card P1.F5b.1, D-82). Until card P1.F5b.2b builds the child commit, <c>CommitChanges</c> is refused with it too.
    /// </summary>
    /// <remarks>Internal until the nested ObjectSpace is documented (card P1.F5b.6).</remarks>
    internal const string NestedRefused = "SPO1300";

    /// <summary>
    /// A query or <c>FindObject</c> on a <c>[SpoNonPersistent]</c> class (card P1.F5b.4): nothing of it is stored, so there is nothing to read.
    /// Until an application-provided source exists (card P1.F5b.11) the application creates or fills such objects itself.
    /// </summary>
    /// <remarks>Internal until the nested ObjectSpace and non-persistent classes are documented (card P1.F5b.6).</remarks>
    internal const string NonPersistentNotQueryable = "SPO1318";

    /// <summary>
    /// A read that needs a database on a non-persistent ObjectSpace made without a link (card P1.F5b.5): a query, a load or a reload of
    /// an object it does not hold. Only the objects created in it exist there; <c>GetObjectByKey</c> finds them and nothing else.
    /// </summary>
    /// <remarks>Internal until the non-persistent ObjectSpace is documented (card P1.F5b.6).</remarks>
    internal const string NonPersistentNoLink = "SPO1319";

    /// <summary>
    /// A read through the ObjectSpace a non-persistent ObjectSpace is linked to, after that one was disposed (card P1.F5b.5). The objects
    /// the non-persistent ObjectSpace holds stay usable.
    /// </summary>
    /// <remarks>Internal until the non-persistent ObjectSpace is documented (card P1.F5b.6).</remarks>
    internal const string NonPersistentLinkDisposed = "SPO1320";

    /// <summary>
    /// A member that writes to the database, locks or assigns numbers (<c>ExecuteDelete</c>, <c>ExecuteSql</c>, <c>GetForUpdate</c>,
    /// <c>ExecuteInTransaction</c>, the number administration) on a non-persistent ObjectSpace (card P1.F5b.5). Nothing was sent.
    /// </summary>
    /// <remarks>Internal until the non-persistent ObjectSpace is documented (card P1.F5b.6).</remarks>
    internal const string NonPersistentSpaceRefused = "SPO1321";

    /// <summary>
    /// A source of a non-persistent class returned something that cannot join the ObjectSpace (card P1.F5b.11): null, an object of another
    /// class, one without a key, a key twice in one answer, one that belongs to or refers to another ObjectSpace, or another object than the key asked for.
    /// </summary>
    public const string SourceResultUnusable = "SPO1323";

    /// <summary>A sync query or lookup over a non-persistent class whose source answers async calls only (card P1.F5b.11).</summary>
    public const string SourceAsyncOnly = "SPO1324";

    /// <summary>
    /// A query or lookup over a non-persistent class with a source in a data layer whose query filter or field access applies to the class
    /// (card P1.F5b.11): the library cannot apply it to the source's objects. The source was not asked.
    /// </summary>
    public const string SourceRestricted = "SPO1326";

    /// <summary>
    /// The execution context requested acting on behalf of another actor, but no <c>ISpoAuditAccess</c> is registered or it denied
    /// <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditPermission.Impersonate"/> (D-92, card P1.F15.6). Nothing was saved.
    /// </summary>
    public const string AuditImpersonationNotAllowed = "SPO1382";

    /// <summary>
    /// A write path that cannot produce per-row audit entries targeted an entity at audit level Changes or higher without the caller
    /// explicitly accepting an unaudited write (D-92, card P1.F15.7). Nothing was written.
    /// </summary>
    public const string UnauditedWriteRefused = "SPO1383";

    /// <summary>
    /// A raw SQL read was executed on a model that has at least one entity at audit level <c>Reads</c> without naming its target
    /// tables in <c>SpoSqlOptions.Tables</c> (D-92, card P1.F15.9). Nothing was executed.
    /// </summary>
    public const string RawReadTablesRequired = "SPO1384";

    /// <summary>
    /// An audit log operation (<c>ForObject</c>, <c>Query</c>, <c>ReadsOf</c>, <c>Decrypt</c>, <c>Purge</c>, <c>Seal</c>, or <c>Verify</c>)
    /// was denied because the caller lacks the required <c>ISpoAuditAccess</c> permission or called a system-only operation on a normal ObjectSpace
    /// (D-92, cards P1.F15.10 and P1.F15.13).
    /// </summary>
    public const string AuditAccessDenied = "SPO1385";

    /// <summary>
    /// An audit trail operation was called on a model that has no audit tables (all classes are at level <c>Basic</c>) or no read audit tables
    /// (D-92, card P1.F15.10).
    /// </summary>
    public const string AuditNotEnabled = "SPO1386";

    /// <summary>
    /// <c>GetStateAt</c> or <c>Revert</c> targeted a point in time before the entity's last <c>LevelChanged</c> to <c>Values</c> or higher,
    /// so complete value history is not available (D-92, card P1.F15.11).
    /// </summary>
    public const string AuditHistoryIncomplete = "SPO1388";

    /// <summary>
    /// <c>Revert</c> was refused: the target commit is not an <c>Update</c> of the object, a needed value is excluded/hashed/erased,
    /// or a later commit modified the same fields (D-92, card P1.F15.11).
    /// </summary>
    public const string AuditRevertRefused = "SPO1389";

    /// <summary>
    /// An audit reason or correlation id was empty, too long, not well-formed text or held a control character (D-92, card P1.F26.47). Raised
    /// where the value is set, on a client before anything is sent and on a server before anything is read or written.
    /// </summary>
    public const string AuditTextInvalid = "SPO1393";

    /// <summary>A retention policy purpose is not a valid purpose identifier (letters, digits, dots, at most 64 characters; card P1.F17.2).</summary>
    public const string RetentionPurposeInvalid = "SPO1477";

    /// <summary>A retention policy row already exists for the same tenant, company, purpose, and <c>ValidFrom</c> date (append-only; card P1.F17.2).</summary>
    public const string RetentionPolicyExists = "SPO1478";

    /// <summary>A retention policy row with a <c>ValidFrom</c> date in the past requires a non-empty <c>backdate</c> audit reason (card P1.F17.2).</summary>
    public const string RetentionBackdateRequired = "SPO1479";

    /// <summary>A company-specific retention policy row cannot be set when the model is not in company mode (card P1.F17.2).</summary>
    public const string RetentionCompanyModeRequired = "SPO1480";

    /// <summary>A file or image that already belongs to an object's property was given to another one; each upload has one owner, and <c>CommitChanges</c> writes nothing (D-90, card P1.F5d.1b).</summary>
    public const string FileAlreadyOwned = "SPO1601";

    /// <summary>A new file or image that no object's property owns at the commit; nothing is written (D-90, card P1.F5d.1b).</summary>
    public const string FileWithoutOwner = "SPO1602";

    /// <summary>A new file or image was committed without content; create it from a stream (D-90, card P1.F5d.3).</summary>
    public const string FileWithoutContent = "SPO1616";

    /// <summary>File maintenance needs a system ObjectSpace outside a transaction block (D-90, card P1.F5d.5b).</summary>
    public const string FileMaintenanceRefused = "SPO1626";

    /// <summary>File rows were asked for directly while a query filter, a field rule or a missing read grant restricts a class that owns such files (D-90, card P1.F5d.8). Read them through the owner.</summary>
    public const string FileReadRestricted = "SPO1631";

    /// <summary>The object handle is malformed or names a class or key the model cannot read.</summary>
    public const string InvalidObjectHandle = "SPO1633";

    /// <summary>
    /// An <c>UPDATE</c> or <c>DELETE</c> on an audit table was refused by the table's guard trigger (D-92, card P1.F12.13). Thrown by the
    /// SQL Server provider; the transaction is rolled back. Experimental (D-64).
    /// </summary>
    public const string AuditTableAppendOnly = "SPO1381";

    /// <summary>
    /// <c>ToSqlString(includeValues: true)</c> on a data layer that did not switch on <c>LogParameterValues</c> (D-190, card P1.F23.4): the
    /// switch is the one place that allows values.
    /// </summary>
    public const string ParameterValuesNotEnabled = "SPO1494";

    internal SpoObjectSpaceException(string code, string message, SpoKeyValue? key = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        Key = key;
    }

    /// <summary>The stable error code, the same in every language.</summary>
    public string Code { get; }

    /// <summary>The key of the row the error is about, or null when the code is not about one row.</summary>
    public SpoKeyValue? Key { get; }

    /// <summary>
    /// The CLR name of the class the error is about, where a middle-tier server maps the code (card P1.F26.22: SPO1164, SPO1170, SPO1188), so the
    /// server never reads the message; null otherwise.
    /// </summary>
    internal string? EntityName { get; init; }

    /// <summary>The CLR name of the property the error is about (SPO1170), for the same mapping; null otherwise.</summary>
    internal string? PropertyName { get; init; }
}
