using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Runtime.Versioning;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>A unit of work over one connection: tracks entities, loads them by key and saves changes atomically (D-29).</summary>
/// <remarks>
/// Not thread-safe: a call made while another call is running (re-entrant or from another thread) throws a
/// <c>SpoObjectSpaceException</c> with code SPO1010, and any call after disposal throws <see cref="ObjectDisposedException"/>.
/// A persistent root commits in its own transaction, or participates in the transaction of an enclosing block.
/// A nested ObjectSpace merges into its parent. A non-persistent ObjectSpace accepts changes in memory.
/// Sync and async members share the same operation semantics.
/// A save whose rows changed since they were read throws <c>SpoConcurrencyException</c> (SPO1017) and writes nothing.
/// An entity with soft delete is soft-deleted; an <c>SPOLiteObject&lt;TKey&gt;</c> or an entity with soft delete switched off is really deleted by the next save.
/// A sync member that touches the database cannot run in a browser: it is marked unsupported there (the build warns, CA1416) and
/// throws SPO1091 at run time; use its async twin. The sync query terminals (<c>ToList()</c>, <c>First()</c>, ...) throw the same.
/// Disposing an ObjectSpace with changes that were not committed discards them silently; <c>DisposeAsync</c> closes the connection through its async path.
/// </remarks>
public interface ISpoObjectSpace : IDisposable, IAsyncDisposable
{
    /// <summary>Whether this ObjectSpace has been disposed.</summary>
    bool IsDisposed { get; }

    /// <summary>Queries the registered entity or view whose CLR type is supplied at run time.</summary>
    /// <param name="entityType">The registered CLR type of the entity or view.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entityType"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the type is non-persistent (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    [RequiresDynamicCode("A query for a runtime entity type constructs a closed generic query type.")]
    IQueryable Query(Type entityType);

    /// <summary>Gets a registered entity or view by key and runtime CLR type.</summary>
    /// <param name="entityType">The registered CLR type of the entity or view.</param>
    /// <param name="key">The key of the requested row.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entityType"/> or <paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException">The key does not fit the entity or view key.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside this model (SPO1008), or this ObjectSpace is discarded (SPO1015).</exception>
    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    object? GetObjectByKey(Type entityType, SpoKeyValue key);

    /// <summary>Asynchronously gets a registered entity or view by key and runtime CLR type.</summary>
    /// <param name="entityType">The registered CLR type of the entity or view.</param>
    /// <param name="key">The key of the requested row.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entityType"/> or <paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException">The key does not fit the entity or view key.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside this model (SPO1008), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The runtime overload takes a required Type and key. The generic overload takes a type argument and a key.")]
    Task<object?> GetObjectByKeyAsync(Type entityType, SpoKeyValue key, CancellationToken cancellationToken = default);

    /// <summary>Formats the class and canonical key of a registered persistent object as a stable URL-safe handle.</summary>
    /// <param name="entity">The persistent object whose key is already assigned.</param>
    /// <returns>A handle including the originating tenant for a tenant-scoped object.</returns>
    /// <remarks>An unsupported class or key throws <c>SpoObjectSpaceException</c> (SPO1633). Formatting uses no database call.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="entity"/> is null.</exception>
    /// <exception cref="NotSupportedException">This implementation does not support object handles.</exception>
    string GetObjectHandle(object entity) => throw new NotSupportedException();

    /// <summary>Formats a registered persistent object's handle, observing cancellation before reading its key.</summary>
    /// <inheritdoc cref="GetObjectHandle(object)" path="/returns|/remarks|/exception"/>
    /// <param name="entity">The persistent object whose key is already assigned.</param>
    /// <param name="cancellationToken">Cancels formatting before the key is read.</param>
    Task<string> GetObjectHandleAsync(object entity, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Gets the object identified by a handle through the current ObjectSpace.</summary>
    /// <param name="handle">The handle produced by <see cref="GetObjectHandle"/>.</param>
    /// <returns>The visible object, or null when the row is missing, filtered or in another tenant.</returns>
    /// <remarks>An invalid handle throws <c>SpoObjectSpaceException</c> (SPO1633).</remarks>
    /// <exception cref="NotSupportedException">This implementation does not support object handles.</exception>
    [UnsupportedOSPlatform("browser")]
    object? GetObjectByHandle(string handle) => throw new NotSupportedException();

    /// <summary>Asynchronously gets the object identified by a handle through the current ObjectSpace.</summary>
    /// <inheritdoc cref="GetObjectByHandle(string)" path="/returns|/remarks|/exception"/>
    /// <param name="handle">The handle produced by <see cref="GetObjectHandle"/>.</param>
    /// <param name="cancellationToken">Cancels resolution and any database read.</param>
    Task<object?> GetObjectByHandleAsync(string handle, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Finds the first match for a filter over a registered runtime CLR type.</summary>
    /// <param name="entityType">The registered CLR type of the entity or view.</param>
    /// <param name="filter">The filter used to select the first matching row.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entityType"/> or <paramref name="filter"/> is null.</exception>
    /// <exception cref="ArgumentException">The filter targets a type incompatible with the requested type.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the type is non-persistent (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="T:Frelis.SPO.Core.Query.SpoQueryNotSupportedException">The filter or query shape is unsupported.</exception>
    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    object? FindObject(Type entityType, Query.SpoFilter filter);

    /// <summary>Asynchronously finds the first match for a filter over a registered runtime CLR type.</summary>
    /// <param name="entityType">The registered CLR type of the entity or view.</param>
    /// <param name="filter">The filter used to select the first matching row.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entityType"/> or <paramref name="filter"/> is null.</exception>
    /// <exception cref="ArgumentException">The filter targets a type incompatible with the requested type.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the type is non-persistent (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="T:Frelis.SPO.Core.Query.SpoQueryNotSupportedException">The filter or query shape is unsupported.</exception>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    [RequiresDynamicCode("Runtime entity access constructs a closed generic entity accessor.")]
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The runtime overload takes a required Type and filter. The generic overload requires a type argument or a typed predicate.")]
    Task<object?> FindObjectAsync(Type entityType, Query.SpoFilter filter, CancellationToken cancellationToken = default);

    /// <summary>Evaluates an aggregate over the visible rows that match a filter for a runtime entity type.</summary>
    /// <param name="entityType">The registered CLR type of the entity or view.</param>
    /// <param name="aggregate">The aggregate to run in the database.</param>
    /// <param name="field">A mapped scalar property name, or null for Count and Exists.</param>
    /// <param name="filter">The filter applied before aggregation.</param>
    /// <returns>The boxed LINQ aggregate result, or null for an empty nullable minimum, maximum or average.</returns>
    /// <remarks>Uses the same access and empty-result rules as a query. Experimental (D-64).</remarks>
    [UnsupportedOSPlatform("browser")]
    [RequiresDynamicCode("Runtime evaluation constructs a closed generic query and aggregate.")]
    [RequiresUnreferencedCode("Runtime evaluation reads the mapped CLR property for the aggregate selector.")]
    object? Evaluate(Type entityType, Query.SpoAggregate aggregate, string? field, Query.SpoFilter filter) => throw new NotSupportedException();

    /// <summary>Asynchronously evaluates an aggregate over the visible rows that match a filter for a runtime entity type.</summary>
    /// <inheritdoc cref="Evaluate(Type, Query.SpoAggregate, string, Query.SpoFilter)" path="/returns|/remarks"/>
    /// <param name="entityType">The registered CLR type of the entity or view.</param>
    /// <param name="aggregate">The aggregate to run in the database.</param>
    /// <param name="field">A mapped scalar property name, or null for Count and Exists.</param>
    /// <param name="filter">The filter applied before aggregation.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    [RequiresDynamicCode("Runtime evaluation constructs a closed generic query and aggregate.")]
    [RequiresUnreferencedCode("Runtime evaluation reads the mapped CLR property for the aggregate selector.")]
    Task<object?> EvaluateAsync(Type entityType, Query.SpoAggregate aggregate, string? field, Query.SpoFilter filter, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>The execution context this ObjectSpace was opened with; <see cref="SpoExecutionContext.Empty"/> (never null) when none was passed (CTX-01).</summary>
    /// <remarks>The context supplies the actor and row scope used by the ObjectSpace. Hooks and policies can read it. Experimental (D-64).</remarks>
    ISpoExecutionContext Context => SpoExecutionContext.Empty;

    /// <summary>Audit trail operations (reading history, decrypting, purging, sealing, verifying, reconstructing, and reverting; D-92, card P1.F15.10).</summary>
    /// <remarks>Experimental (D-64).</remarks>
    Frelis.SPO.Abstractions.Audit.ISpoAudit Audit => throw new NotSupportedException();

    /// <summary>The maintenance of file content: removing orphans and moving content between stores (D-90, card P1.F5d.5b).</summary>
    /// <remarks>Experimental (D-64). Only a system ObjectSpace of a model with file stores runs these calls.</remarks>
    Frelis.SPO.Abstractions.Files.ISpoFiles Files => throw new NotSupportedException();

    /// <summary>The reason written into the audit entries of this ObjectSpace's next commit; null (the default) for the context's, if any.</summary>
    /// <value>Text of 1 to 1000 characters, well formed and without control characters; any other value is <c>SPO1393</c>.</value>
    /// <remarks>
    /// Cleared when a commit succeeds, so it never labels a later one, and by <c>Rollback</c>; kept when a commit fails, so a retry carries it.
    /// Inside a transaction block it is cleared when the block commits. Only the ObjectSpace that writes to the database counts: a value set
    /// on a nested ObjectSpace is not carried to its parent; set it on the root. A remote ObjectSpace sends it with the commit; the server
    /// checks it again and uses it as audit text only, and a server hook may set another. Without audit tables it has no effect. Stored
    /// readable: no personal data. The ObjectSpaces of FrankenSPO keep it; the default implementation of this member does not support it:
    /// it reads null and its setter throws <see cref="NotSupportedException"/>. Experimental (D-92, D-64).
    /// </remarks>
    string? AuditReason
    {
        get => null;
        set => throw new NotSupportedException();
    }

    /// <summary>The correlation id written into the audit entries of this ObjectSpace's next commit; null (the default) for the context's or the transaction block's.</summary>
    /// <value>Text of 1 to 200 characters, well formed and without control characters; any other value is <c>SPO1393</c>. An application may pass its current trace id.</value>
    /// <remarks>The same rules as <see cref="AuditReason"/>. Experimental (D-92, D-64).</remarks>
    string? AuditCorrelationId
    {
        get => null;
        set => throw new NotSupportedException();
    }

    /// <summary>The token of the database call in flight; <see cref="CancellationToken.None"/> when no call runs.</summary>
    /// <remarks>
    /// Per call, not per ObjectSpace (D-81): it links the token passed to the call, the request-aborted token and the timeout the
    /// ObjectSpace was opened with. A hook gets the same token through its context. When none of the three can cancel, the call has
    /// no token of its own and this is <see cref="CancellationToken.None"/> even while it runs; <see cref="Cancel"/> still reaches
    /// that call. Safe to read from another thread and from a hook. Experimental (D-64).
    /// </remarks>
    CancellationToken CancellationToken { get; }

    /// <summary>Cancels the database call in flight; with no call in flight, cancels the next one (once).</summary>
    /// <remarks>
    /// Safe to call from another thread (a Cancel button during an async commit) and from a hook; it never throws SPO1010.
    /// Cancellation is observed at statement boundaries: a statement that takes a token is interrupted, one that cannot (SQLite, a
    /// sync call) finishes first. The cancelled call throws <see cref="OperationCanceledException"/>. A cancelled commit rolls back
    /// and writes nothing; values, change bits and old values stay, so the same ObjectSpace can commit again. Once <c>COMMIT</c> has
    /// started a commit is not cancelled any more, and the hooks behind it run. Experimental (D-64, D-81).
    /// </remarks>
    void Cancel();

    /// <summary>The ObjectSpace this one is nested in; null for a root ObjectSpace (card P1.F5b.1, D-82).</summary>
    /// <remarks>Experimental (D-64).</remarks>
    ISpoObjectSpace? Parent { get; }

    /// <summary>Whether this ObjectSpace was made by <see cref="CreateNestedObjectSpace"/>: it holds copies of the objects it touches and never talks to the database itself.</summary>
    /// <remarks>Experimental (D-64).</remarks>
    bool IsNested { get; }

    /// <summary>Creates a child ObjectSpace, a unit of work inside this one, for a dialog or a wizard (D-82); a child of a child is allowed.</summary>
    /// <returns>An empty ObjectSpace whose <see cref="Parent"/> is this one.</returns>
    /// <remarks>
    /// <para>
    /// The child holds its own copy of every object it touches: <c>child.GetObject(obj)</c> returns the copy, made on first touch from the
    /// parent's instance (its current values, not the database's), and so do a query result, a reference that is followed and
    /// <c>GetObjectByKey</c>. Changes to a copy are not visible on the parent's instance. <c>parent.GetObject(copy)</c> returns the parent's
    /// instance. A child query runs its SQL through the root's connection and maps each row through the identity maps of the chain, the
    /// nearest tracked instance first: an object marked for delete anywhere in the chain is hidden, and an object that is new in the parent
    /// is not a query result (as inside one ObjectSpace). <c>Count</c>, <c>Any</c> and aggregates come from the database only.
    /// </para>
    /// <para>
    /// A child never writes to the database and never assigns numbers. A copy runs no load hook and raises no <c>ObjectLoaded</c>.
    /// A child of a remote ObjectSpace reads through the same operation seam as its root. An object that is new in an ancestor has a copy
    /// too (<c>GetObject</c>, <c>GetObjectByKey</c>, a reference that is followed), which the child treats as a saved object.
    /// </para>
    /// <para>
    /// <c>CommitChanges</c> of a child merges its changes into its parent and runs no statement; only the root writes. First the saving
    /// passes of a commit run in the child (<c>Committing</c>, <c>OnSaving</c> and <c>OnDeleting</c> with <c>IsNestedCommit</c>,
    /// <c>ObjectSaving</c>, <c>ObjectDeleting</c>); the server hooks, numbers, the write gate and the hooks and events behind a commit
    /// run only at the root, which runs the saving hooks again. Then the parent raises <see cref="NestedCommitting"/>, everything is
    /// checked, and all problems are reported at once (SPO1315, with nothing merged): a property the parent or another child changed
    /// after this child copied it, a delete of an object that changed, a change of an object that was deleted, a new <c>Id</c> the parent
    /// holds, and a reference the parent cannot take. The merge copies the changed properties into the parent's instances through their
    /// setters, creates the new objects (without <c>AfterConstruction</c>) and marks the deleted ones; then the parent raises
    /// <see cref="NestedCommitted"/>. The child stays usable: its objects are clean, and a new object's <c>Id</c> is fixed. The many-to-many
    /// links the child added or removed move up as pairs of the parent's instances (the same pair twice is one change), and the parent's loaded
    /// collections follow. A commit returns a <see cref="SpoCommitResult"/> with <see cref="SpoCommitResult.IsNestedCommit"/> set: the same instance
    /// <see cref="SpoNestedCommittedEventArgs.Result"/> carries; its lists hold the parent's instances. If
    /// a setter hook or a handler throws during the merge, the merge still completes and the commit throws
    /// <c>SpoAfterCommitException</c> (SPO1087).
    /// </para>
    /// <para>
    /// Disposing a child discards its changes; disposing a parent disposes its open children, which then throw
    /// <see cref="ObjectDisposedException"/>. The whole tree is used by one thread at a time: while a call runs on any of its ObjectSpaces,
    /// a call on any of them is refused (SPO1010), except from the hooks and handlers, which may do on another ObjectSpace of the tree what
    /// they may do on their own (SPO1085 otherwise, a commit among it). <see cref="Cancel"/> on an ObjectSpace also cancels the calls in
    /// flight below it, and a call made inside an ancestor's call is cancelled with that call. <see cref="Rollback"/> of a child touches the
    /// child only. <see cref="ReloadObject"/> and <see cref="Refresh"/> of a child copy again from the nearest ancestor that holds the
    /// object, with no statement, and the copy starts from that moment for conflicts; an object that is deleted there leaves the child
    /// (SPO1092 for <c>ReloadObject</c>); only an object no ancestor holds is read from the database.
    /// </para>
    /// Experimental (D-64, D-82).
    /// </remarks>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">This ObjectSpace is discarded after an uncertain commit (SPO1015), or is busy (SPO1010).</exception>
    ISpoObjectSpace CreateNestedObjectSpace();

    /// <summary>Whether this ObjectSpace was made by <see cref="CreateNonPersistentObjectSpace"/> (or <c>SpoModel.CreateNonPersistentObjectSpace</c>): it holds any objects and never writes.</summary>
    /// <remarks>Experimental (D-64).</remarks>
    bool IsNonPersistent { get; }

    /// <summary>Creates an ObjectSpace that holds any objects, persistent classes included, and never writes to the database, for a preview or a calculation (D-112).</summary>
    /// <returns>An empty non-persistent ObjectSpace linked to this one.</returns>
    /// <remarks>
    /// <para>
    /// Like a child, it reads through this ObjectSpace: <c>GetObject</c>, <c>GetObjectByKey</c> and queries copy what this ObjectSpace holds and
    /// read the rest through its connection with the same translator, so a query runs in SQL and is never evaluated on the client. A read
    /// enters this ObjectSpace's busy guard (the tree is used by one thread at a time) and, once this ObjectSpace is disposed, is the typed
    /// error SPO1320; the objects the non-persistent ObjectSpace already holds stay usable.
    /// </para>
    /// <para>
    /// Unlike a child it is not nested: <see cref="Parent"/> is null and <see cref="IsNested"/> false, and nothing is ever merged into this
    /// ObjectSpace. <c>CommitChanges</c> runs the saving passes (with <c>IsInMemoryCommit</c> true on the hook contexts), accepts the changes
    /// in memory so <see cref="IsModified"/> is false again, runs <c>OnSaved</c> and <c>OnDeleted</c> and raises <c>Committed</c> with the local
    /// lists. It sends no statement, takes no lock, assigns no number and runs no server hook or write gate; blocks, locks, bulk statements,
    /// raw writes and number administration are the typed error SPO1321. A delete is in memory only: the object leaves the ObjectSpace.
    /// <see cref="Rollback"/> is local; <see cref="ReloadObject"/> copies the current instance of this ObjectSpace again and never reads the
    /// database for an object this ObjectSpace holds. It can have children and non-persistent ObjectSpaces of its own.
    /// </para>
    /// Experimental (D-64, D-112).
    /// </remarks>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">This ObjectSpace is discarded after an uncertain commit (SPO1015), or is busy (SPO1010).</exception>
    ISpoObjectSpace CreateNonPersistentObjectSpace();

    /// <summary>Creates a new entity that belongs to this ObjectSpace; it is inserted by the next save.</summary>
    /// <typeparam name="T">The entity type; it must be in the model.</typeparam>
    /// <returns>The new, tracked entity, after its <c>AfterConstruction</c> hook ran.</returns>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The key is a string and is still null or empty after construction (SPO1065); use <see cref="CreateObject{T}(SpoKeyValue)"/>.</exception>
    /// <remarks>
    /// An empty <see cref="Guid"/> <c>Id</c> is filled with a UUIDv7 from the model's time provider, and <c>0</c>
    /// is a valid <see cref="int"/> or <see cref="long"/> key, so a second new object that still has <c>0</c> is a duplicate. For a
    /// <see cref="string"/>, <see cref="int"/> or <see cref="long"/> key pass it to <see cref="CreateObject{T}(SpoKeyValue)"/>.
    /// <c>AfterConstruction</c> runs once, after the key is set and the object is tracked; if it throws, the object is not tracked.
    /// An object made with <c>new</c> is never tracked: this call is the only way a new object joins an ObjectSpace. Experimental (D-64, D-80).
    /// </remarks>
    T CreateObject<T>() where T : SPOLiteObject;

    /// <summary>Creates a new entity with the given key that belongs to this ObjectSpace; it is inserted by the next save.</summary>
    /// <typeparam name="T">The entity type; it must be in the model.</typeparam>
    /// <param name="key">The <c>Id</c> of the new entity; a <see cref="string"/>, <see cref="int"/>, <see cref="long"/> or <see cref="Guid"/> converts implicitly. An empty <see cref="Guid"/> is filled with a UUIDv7.</param>
    /// <returns>The new, tracked entity, after its <c>AfterConstruction</c> hook ran.</returns>
    /// <exception cref="ArgumentException">The key does not have the type of the entity's <c>Id</c>, or another tracked entity of the type already has it.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The key is an empty string (SPO1065).</exception>
    /// <remarks>
    /// The key is checked before an instance is created, so a refused key runs no hook and tracks nothing. Experimental (D-64, D-80).
    /// </remarks>
    T CreateObject<T>(SpoKeyValue key) where T : SPOLiteObject;

    /// <summary>Creates a new entity of a type known only at run time; the same rules as <see cref="CreateObject{T}()"/>.</summary>
    /// <param name="type">The entity type; it must be an entity of the model.</param>
    /// <returns>The new, tracked entity, after its <c>AfterConstruction</c> hook ran.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is null.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is not an entity of the model (SPO1008), or its string key is still empty after construction (SPO1065).</exception>
    /// <remarks>The instance comes from the generated factory; no reflection. Experimental (D-64, D-80).</remarks>
    SPOLiteObject CreateObject(Type type);

    /// <summary>Creates a new tracked object of the source's concrete class and clones its owned objects.</summary>
    /// <param name="source">The object tracked by this ObjectSpace.</param>
    /// <param name="options">The copy options. Null copies only ordinary readable values.</param>
    /// <returns>The new object. A later commit saves it and the new owned objects.</returns>
    /// <remarks>
    /// Ordinary references and many-to-many links keep their targets. File and image properties get independent owned copies.
    /// Clone assigns new keys and system values through the normal creation and commit pipeline.
    /// </remarks>
    /// <typeparam name="T">The requested CLR type of the source and result.</typeparam>
    [UnsupportedOSPlatform("browser")]
    T Clone<T>(T source, SpoCloneOptions? options = null) where T : SPOLiteObject;

    /// <summary>Clones a tracked object and its owned graph, loading any required associations asynchronously.</summary>
    /// <param name="source">The object tracked by this ObjectSpace.</param>
    /// <param name="options">The copy options. Null copies only ordinary readable values.</param>
    /// <param name="cancellationToken">Cancels the clone and its source loads.</param>
    /// <returns>The new object and its owned graph, with independent copies of its file and image properties.</returns>
    /// <typeparam name="T">The requested CLR type of the source and result.</typeparam>
    Task<T> CloneAsync<T>(T source, SpoCloneOptions? options = null, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>Marks a tracked object for delete; the next commit soft-deletes an entity with soft delete (sets <c>IsDeleted</c> and <c>DeletedAt</c>) and deletes the row of any other.</summary>
    /// <param name="obj">The tracked object. A new, never committed object is untracked at once and gets no hook; marking a marked object again does nothing.</param>
    /// <remarks>An object this ObjectSpace does not track throws a <c>SpoObjectSpaceException</c> (SPO1012). A soft-deleted row is kept; it is only hidden.</remarks>
    void Delete(SPOLiteObject obj);

    /// <summary>Marks several tracked objects for delete, in order, as one call.</summary>
    /// <param name="objects">The tracked objects.</param>
    /// <exception cref="ArgumentException">An element is null; nothing was marked.</exception>
    /// <remarks>All or nothing: every element is checked first, so an element that is not tracked (SPO1012) or null marks nothing. Experimental (D-64, D-80).</remarks>
    void Delete(IEnumerable<SPOLiteObject> objects);

    /// <summary>Marks a soft-deleted object to be made live again by the next commit.</summary>
    /// <param name="obj">A tracked object that was loaded as deleted (<c>IsDeleted</c> is true), for example from a query with <c>OnlyDeleted()</c>.</param>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The object is not deleted (SPO1094), or not tracked (SPO1012).</exception>
    /// <remarks>
    /// The commit writes it as a change: the deleted columns are cleared, <c>ModifiedAt</c> and <c>ModifiedBy</c> are stamped and the
    /// version goes up, with the version check; <c>OnSaving</c>, <c>OnSavingServer</c> and <c>OnSaved</c> run for it. A class without
    /// soft delete is a <c>SpoQueryNotSupportedException</c> (SPO1013) that names the class. <see cref="Rollback"/> clears the mark;
    /// a rejected or failed commit keeps it. Experimental (D-64, D-80).
    /// </remarks>
    void Restore(SPOLiteObject obj);

    /// <summary>Marks an object of a class with soft delete to be removed for real by the next commit.</summary>
    /// <param name="obj">A tracked object that is soft-deleted, or one marked for delete in this unit.</param>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The object is neither deleted nor marked for delete (SPO1094), is not tracked (SPO1012), or belongs to a remote ObjectSpace (SPO1216).</exception>
    /// <remarks>
    /// The commit runs <c>OnDeleting</c> with <c>IsPurge</c> true and <c>IsSoftDelete</c> false, sends one <c>DELETE</c> with the
    /// version check (no soft-delete update before it), then <c>OnDeleted</c>. A row that is no longer there fails the commit: a
    /// concurrency conflict (SPO1017) for a class with a version, "row missing" (SPO1021) for one without. A class without soft
    /// delete is a <c>SpoQueryNotSupportedException</c> (SPO1013) that names the class: its <c>Delete</c> already removes the row.
    /// <see cref="Rollback"/> clears the mark; a rejected or failed commit keeps it. Experimental (D-64, D-80).
    /// </remarks>
    void Purge(SPOLiteObject obj);

    /// <summary>Discards every pending change in memory, without a database call.</summary>
    /// <remarks>
    /// Changed objects get the values of load or of their last commit back and are no longer changed; new objects leave the
    /// ObjectSpace (using one with it afterwards is "not tracked", SPO1012); objects marked for delete stay tracked and are no longer
    /// marked; restore and purge marks are cleared. The old values are restored through the system path: no <c>OnChanging</c> or <c>OnChanged</c> runs, and
    /// <c>PropertyChanged</c> is raised once per restored property, so a bound view updates. A failed commit undoes nothing; this
    /// does, the values hooks set included. In a transaction block, this discards in-memory changes made since the last write. Reentrant calls during a commit and restricted hook or event calls are refused (SPO1085). Reference properties are
    /// restored like other values; a loaded navigation whose key went back reads as not loaded. Sync only. Experimental (D-64, D-80).
    /// </remarks>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">This ObjectSpace is discarded or busy, or the current hook or event does not permit the call.</exception>
    void Rollback();

    /// <summary>Discards the pending change of one object in memory; the other objects keep theirs. No database call (card P1.F5b.10).</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <remarks>
    /// <para>A changed object gets the values of load or of the last commit back (through the system path, as <see cref="Rollback"/>: only
    /// <c>PropertyChanged</c> is raised), a delete, restore or purge mark is cleared, and the pending many-to-many links of the object are
    /// undone in the loaded collections of both ends. A new object leaves the ObjectSpace, together with the new objects its loaded
    /// aggregated associations hold; a stored object there keeps its own change, and so does every object that refers to the discarded one:
    /// a commit then refuses a reference to an object that is gone. Marks that a commit which did not finish had put on owned objects are
    /// taken back with the owner's; discarding one such object alone makes the next commit mark it again. Nothing happens to an object
    /// without a pending change.</para>
    /// <para>Inside a transaction block only what the block has not written is discarded; a delete the block has written stays. In a nested
    /// ObjectSpace the copy goes back to what it was copied or last merged as; <c>ReloadObject</c> copies the parent's values again. There
    /// is no way to mark an object changed without a setter. Refused from a commit, a hook or a handler (SPO1085). Experimental (D-64).</para>
    /// </remarks>
    void Discard(SPOLiteObject obj);

    /// <summary>Reads a tracked object's row again and applies it, dropping the object's changes.</summary>
    /// <param name="obj">A stored object this ObjectSpace tracks; any untracked one is SPO1012.</param>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The row is gone or soft-deleted (SPO1092: the changes are dropped and the object leaves the ObjectSpace; <c>Key</c> is the key), or the object is new and has no row (SPO1093: it stays tracked as new).</exception>
    /// <remarks>
    /// Read first: only when the row is there are the changes and a delete mark dropped and the row applied, so a cancelled or failed
    /// read leaves the object exactly as it was. The row is applied while loading: <c>OnLoading</c> and <c>OnLoaded</c> run again,
    /// the version is the row's, and one <c>PropertyChanged</c> with an empty name ("all properties") follows. Navigations that were
    /// loaded are not read again. Refused from a hook or a handler (SPO1085). Experimental (D-64, D-80).
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    void ReloadObject(SPOLiteObject obj);

    /// <summary>Reads a tracked object's row again and applies it; the async twin of <see cref="ReloadObject"/>.</summary>
    /// <param name="obj">A stored object this ObjectSpace tracks.</param>
    /// <param name="cancellationToken">Cancels the call; a cancelled read changes nothing.</param>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    Task ReloadObjectAsync(SPOLiteObject obj, CancellationToken cancellationToken = default);

    /// <summary>Discards every pending change and reads every tracked stored object again.</summary>
    /// <remarks>
    /// New objects leave the ObjectSpace and delete marks are cleared, as on <see cref="Rollback"/>. The rows are read with one keyed
    /// query per entity type (in chunks under the provider's parameter limit), all of them before anything is touched, so a cancelled
    /// or failed refresh changes nothing. Then each row is applied as <see cref="ReloadObject"/> applies it. A tracked object whose
    /// row is gone leaves the ObjectSpace without an exception. Refused from a hook or a handler (SPO1085). Experimental (D-64, D-80).
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    void Refresh();

    /// <summary>Discards every pending change and reads every tracked stored object again; the async twin of <see cref="Refresh"/>.</summary>
    /// <param name="cancellationToken">Cancels the call; a cancelled refresh changes nothing.</param>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>Raised in phase 1 of every commit, also when nothing is pending: what the commit will write, and a way to leave objects out.</summary>
    /// <remarks>
    /// The events are standard .NET events of this ObjectSpace, raised on the thread the commit runs on (for an async commit: the
    /// thread that continues it; no synchronization context is captured or promised). An event without subscribers costs nothing.
    /// <c>Dispose</c> clears every handler list. A handler here may read and change objects through the ObjectSpace as
    /// <c>OnSaving</c> may (D-123); a handler that throws fails the commit before anything is written.
    /// <c>CommitChanges</c>, <c>Rollback</c> and <c>Dispose</c> from any handler are refused (SPO1085). Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler<SpoCommittingEventArgs>? Committing;

    /// <summary>Raised in the saving passes for every object the commit will insert or update, right after the object's own <c>OnSaving</c>.</summary>
    /// <remarks>
    /// Once per object and pass in which the object was due; a class needs no hook of its own for it. A handler may reject, and may
    /// change objects like a hook: an object it changes gets its <c>OnSaving</c> and this event again in the next pass (D-121).
    /// A handler that throws fails the commit; nothing is written. Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler<SpoObjectSavingEventArgs>? ObjectSaving;

    /// <summary>Raised in the saving passes for every stored object the commit will delete, right after the object's own <c>OnDeleting</c>.</summary>
    /// <remarks>Once per commit attempt. A handler may reject. Experimental (D-64, D-79).</remarks>
    event EventHandler<SpoObjectDeletingEventArgs>? ObjectDeleting;

    /// <summary>Raised after the transaction committed for every object the commit inserted or updated, after the object's own <c>OnSaved</c>.</summary>
    /// <remarks>
    /// Observe only: the commit stands. A handler may read and change like <c>OnSaved</c> (D-124); a change waits for the next
    /// commit. Every handler runs whatever an earlier one threw; the failures join the one <c>SpoAfterCommitException</c> (SPO1087).
    /// Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler<SpoObjectEventArgs>? ObjectSaved;

    /// <summary>Raised after the transaction committed for every object the commit deleted, after the object's own <c>OnDeleted</c>.</summary>
    /// <remarks>Observe only, with the rules of <see cref="ObjectSaved"/>. Experimental (D-64, D-79).</remarks>
    event EventHandler<SpoObjectEventArgs>? ObjectDeleted;

    /// <summary>Raised once after each <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> call that ran, with the class, the operation and the number of rows.</summary>
    /// <remarks>Observe only, with the rules of <see cref="ObjectSaved"/>. Experimental (D-64).</remarks>
    event EventHandler<SpoBulkExecutedEventArgs>? BulkExecuted;

    /// <summary>Raised at the end of a successful commit, behind the events of the single objects: what was inserted, updated and deleted.</summary>
    /// <remarks>Also raised when nothing was written. Observe only, with the rules of <see cref="ObjectSaved"/>. Experimental (D-64, D-79).</remarks>
    event EventHandler<SpoCommittedEventArgs>? Committed;

    /// <summary>Raised once when a commit attempt failed for any reason but a cancellation, the uncertain commit (SPO1014) included.</summary>
    /// <remarks>
    /// Raised before the caller gets the exception, and for SPO1014 before the ObjectSpace is discarded. A handler may read state
    /// only; an exception it throws is not passed on, because the caller must get the commit's own. Never raised together with
    /// <see cref="CommitCancelled"/>, and not for a failure of a hook behind the commit (SPO1087: that commit succeeded).
    /// Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler<SpoCommitFailedEventArgs>? CommitFailed;

    /// <summary>Raised once when a commit attempt was cancelled; it was rolled back and the changes are still pending.</summary>
    /// <remarks>Never raised once the statements were committed. A handler may read state only. Experimental (D-64, D-79, D-81).</remarks>
    event EventHandler<SpoCommitCancelledEventArgs>? CommitCancelled;

    /// <summary>Raised after every real change a setter makes to a persistent property of a tracked object.</summary>
    /// <remarks>
    /// After the object's own <c>OnChanged</c> and <c>PropertyChanged</c>; not for an equal value, not while the object loads and not
    /// for a value FrankenSPO writes itself (a stamp of a commit, the version, a generated key). Without a subscriber a setter
    /// allocates nothing more and does not box the values. A handler's exception passes to the code that set the property; the
    /// value is already stored. Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler<SpoObjectChangedEventArgs>? ObjectChanged;

    /// <summary>Raised when the set of objects of the ObjectSpace changed: objects were created, marked for delete, unmarked, or left.</summary>
    /// <remarks>
    /// One event per kind and call, with every object of that kind. A bound list follows it without a new query. Raised inside the
    /// call that changed the set (a handler may read the ObjectSpace, nothing else; its exception passes to the caller, and the
    /// change has already happened), except for <c>CreateObject</c>, which announces the complete object after its
    /// <c>AfterConstruction</c>, and for a commit, which reports committed deletes with the rules of the events behind a commit.
    /// Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler<SpoObjectsChangedEventArgs>? ObjectsChanged;

    /// <summary>Raised after <c>OnLoaded</c> for every object the ObjectSpace materializes from a row.</summary>
    /// <remarks>
    /// Not for an identity-map hit and not for read-only objects. The rules of <c>OnLoaded</c> apply: the handler runs once the
    /// rows of the statement are read, it may read through the ObjectSpace (a lazy read of a reference or a collection among it)
    /// but not change or commit (SPO1085), and a handler that throws fails the load. Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler<SpoObjectEventArgs>? ObjectLoaded;

    /// <summary>Raised when <see cref="IsModified"/> flips, and only then.</summary>
    /// <remarks>
    /// The flip points: the first change, <c>CreateObject</c> or mark of an unmodified ObjectSpace; a successful commit;
    /// <c>Rollback</c>; <c>Refresh</c>; <c>Delete</c> of the last new object; <c>ReloadObject</c> of the last modified object.
    /// Nothing is tracked for it while it has no subscriber. Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler? ModifiedChanged;

    /// <summary>Raised at the start of <see cref="Rollback"/>, before anything is rolled back.</summary>
    /// <remarks>
    /// The order of a rollback: <c>RollingBack</c>, <c>PropertyChanged</c> per restored property, <see cref="ObjectsChanged"/>,
    /// <see cref="ModifiedChanged"/>, <see cref="RolledBack"/>. Experimental (D-64, D-79).
    /// </remarks>
    event EventHandler? RollingBack;

    /// <summary>Raised at the end of <see cref="Rollback"/>.</summary>
    /// <remarks>Experimental (D-64, D-79).</remarks>
    event EventHandler? RolledBack;

    /// <summary>Raised after <c>ReloadObject</c> applied the row to the object.</summary>
    /// <remarks>Not raised by <see cref="Refresh"/>, which has <see cref="Refreshed"/>. Experimental (D-64, D-79).</remarks>
    event EventHandler<SpoObjectEventArgs>? ObjectReloaded;

    /// <summary>Raised at the start of the space-wide <see cref="Refresh"/>, before anything is read.</summary>
    /// <remarks>Experimental (D-64, D-79).</remarks>
    event EventHandler? Refreshing;

    /// <summary>Raised at the end of the space-wide <see cref="Refresh"/>, with the objects that left because their row was gone.</summary>
    /// <remarks>Experimental (D-64, D-79).</remarks>
    event EventHandler<SpoRefreshedEventArgs>? Refreshed;

    /// <summary>Raised on the parent when a nested ObjectSpace commits into it, after the child's saving passes and before anything is checked or merged.</summary>
    /// <remarks>
    /// Observe only: a handler may read, and cannot change either ObjectSpace. A handler that throws stops the child's commit with nothing
    /// merged. Experimental (D-64, D-82).
    /// </remarks>
    event EventHandler<SpoNestedCommittingEventArgs>? NestedCommitting;

    /// <summary>Raised on the parent after a nested ObjectSpace's changes were merged into it.</summary>
    /// <remarks>
    /// The merge stands. A handler may read and change like <c>OnSaved</c>; every handler runs whatever an earlier one threw, and the
    /// failures join the child commit's <c>SpoAfterCommitException</c> (SPO1087). Experimental (D-64, D-82).
    /// </remarks>
    event EventHandler<SpoNestedCommittedEventArgs>? NestedCommitted;

    /// <summary>The objects the next commit would write: new, changed and marked for delete. A new array on every call.</summary>
    /// <remarks>
    /// A snapshot: objects may be deleted, created or changed while it is walked. An object whose value was set back to its original
    /// stays in it, because its change bit stays (D-106). New objects come first, in the order they were created. Experimental (D-64, D-80).
    /// </remarks>
    IReadOnlyList<SPOLiteObject> ModifiedObjects { get; }

    /// <summary>Whether <see cref="ModifiedObjects"/> would not be empty.</summary>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    bool IsModified { get; }

    /// <summary>Whether the object is in <see cref="ModifiedObjects"/>: new, changed or marked for delete.</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <returns>True when the next commit would write it.</returns>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    bool IsModifiedObject(SPOLiteObject obj);

    /// <summary>The tenant of a tracked object's row in tenant mode (D-88), for diagnostics.</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <returns>The tenant of the execution context this ObjectSpace was opened with: one ObjectSpace is one tenant, so every row it
    /// reads or writes is that tenant's.</returns>
    /// <remarks>
    /// Experimental (D-64). It reads no row: the tenant column is hidden and never a property. An ObjectSpace without a tenant, of a
    /// model without tenant mode or a system ObjectSpace, throws SPO1155.
    /// </remarks>
    Guid GetTenantOf(SPOLiteObject obj);

    /// <summary>The company of a tracked object's row in company mode (D-88, D-156): the company its row was saved with, or will be.</summary>
    /// <param name="obj">An object of a company-owned class that this ObjectSpace tracks; any other is SPO1012.</param>
    /// <returns>
    /// For a new object, the company its first save stamps: the one given to <see cref="SetCompanyOf"/>, else its owner's company for an
    /// owned object (an aggregated child), else the execution context's current company. For a saved object, the company of its row.
    /// </returns>
    /// <remarks>
    /// Experimental (D-64). The company column is hidden and never a property: for a saved object whose company this ObjectSpace has
    /// not seen yet, it reads the row's company, within the active companies, once. An object whose class is not company-owned, or an
    /// ObjectSpace of a model without company mode, throws SPO1161.
    /// </remarks>
    Guid GetCompanyOf(SPOLiteObject obj);

    /// <summary>Gets the company of a tracked object, reading its row or its owner asynchronously if necessary.</summary>
    /// <param name="obj">An object of a company-owned class that this ObjectSpace tracks.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <remarks>
    /// Custom implementations may use <see cref="GetCompanyOf"/> for cases they can guarantee require no I/O.
    /// The default cannot determine that from the interface contract and requires an implementation.
    /// </remarks>
    /// <exception cref="NotSupportedException">This ObjectSpace does not provide an asynchronous company lookup.</exception>
    ValueTask<Guid> GetCompanyOfAsync(SPOLiteObject obj, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(obj);
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("This ObjectSpace must implement GetCompanyOfAsync to look up an object's company without synchronous I/O.");
    }

    /// <summary>Puts a new top-level object of a company-owned class into another of the ObjectSpace's active companies (D-88).</summary>
    /// <param name="obj">A new object of a company-owned class that this ObjectSpace tracks; any other is SPO1012.</param>
    /// <param name="companyId">One of the execution context's active companies; any other is SPO1160.</param>
    /// <remarks>
    /// Experimental (D-64). It changes nothing in the database: the first save stamps the row with the company. Without a call, a new
    /// top-level row gets the context's current company. An owned object (an aggregated child whose owner is set) takes its owner's
    /// company and is refused (SPO1163); its owned rows follow it. A saved object cannot be moved in this build (SPO1162). An object
    /// whose class is not company-owned, or an ObjectSpace of a model without company mode, throws SPO1161.
    /// <para>
    /// In a nested ObjectSpace the call also takes a copy of an object an ancestor has not saved: the choice is a pending change of the
    /// copy, which the child's commit takes to the parent. If the object has been saved by then, that commit is refused (SPO1162).
    /// </para>
    /// </remarks>
    void SetCompanyOf(SPOLiteObject obj, Guid companyId);

    /// <summary>Whether the object was created here and is not committed yet.</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <returns>True for a new object.</returns>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    bool IsNewObject(SPOLiteObject obj);

    /// <summary>Whether the object is marked for delete and the delete is not committed yet.</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <returns>True for an object marked with <see cref="Delete(SPOLiteObject)"/>.</returns>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    bool IsObjectToDelete(SPOLiteObject obj);

    /// <summary>What the next commit will do with the object (card P1.F5b.8).</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <returns>
    /// <see cref="SpoPendingIntent.Insert"/> for a new object, <see cref="SpoPendingIntent.Delete"/> or <see cref="SpoPendingIntent.Purge"/>
    /// for one marked for delete or purge, <see cref="SpoPendingIntent.Restore"/> for one marked by <c>Restore</c>,
    /// <see cref="SpoPendingIntent.Update"/> for a saved object a setter changed (or, in a nested ObjectSpace,
    /// a copy whose company <c>SetCompanyOf</c> chose), and <see cref="SpoPendingIntent.None"/> otherwise.
    /// </returns>
    /// <remarks>
    /// It reads the marks and change bits of the object as they are now and runs no SQL. What a commit adds while it runs is not
    /// predicted: the cascade of an aggregated owner marks its owned objects only then, a hook may change or delete, and a
    /// <see cref="Committing"/> handler may leave an object out. A changed many-to-many link changes neither end, so both answer
    /// <see cref="SpoPendingIntent.None"/>. Inside a transaction block the answer is about the next commit, so an object the block has
    /// inserted answers like a saved one although <see cref="IsNewObject"/> is still true. In a nested ObjectSpace it is what the
    /// child's commit merges into the parent; in a non-persistent ObjectSpace and for a non-persistent class it is what the commit
    /// accepts in memory. Experimental (D-64, D-80).
    /// </remarks>
    SpoPendingIntent GetPendingIntent(SPOLiteObject obj);

    /// <summary>The value a persistent property had when the object was loaded or last committed.</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <param name="propertyName">The name of a persistent property of the object.</param>
    /// <returns>The value before the first change since load or the last commit; the current value when the property is unchanged, and for every property of a new object.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    /// <exception cref="Exceptions.SpoFieldNotGrantedException">The property was loaded without its value because a field access does not grant its read (SPO1169).</exception>
    object? GetOriginalValue(SPOLiteObject obj, string propertyName);

    /// <summary>Whether a persistent property of the object can be read: false when it was loaded without its value because a field access of the data layer does not grant its read (card P1.F10.9).</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <param name="propertyName">The name of a persistent property of the object.</param>
    /// <returns>False when reading the property would throw <c>SpoFieldNotGrantedException</c> (SPO1169); true otherwise, also for a property the code set since the load.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    /// <remarks>Lets a user interface hide a field in advance. Experimental (D-64).</remarks>
    bool IsGranted(SPOLiteObject obj, string propertyName);

    /// <summary>Whether a protected value of the object was erased: its key was destroyed, so the property reads as empty (null, or the type's default).</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <returns>True when at least one protected property of the object is erased and was not assigned a new value since.</returns>
    /// <remarks>Experimental (D-93, D-64). A save of the object never writes an erased property back by accident; assigning a new value writes it under a new key.</remarks>
    bool IsErased(SPOLiteObject obj);

    /// <summary>Whether one protected property of the object was erased.</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <param name="propertyName">The name of a persistent property of the object.</param>
    /// <returns>True when the property's key was destroyed and it was not assigned a new value since; false for any other property, protected or not.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    /// <remarks>Experimental (D-93, D-64).</remarks>
    bool IsErased(SPOLiteObject obj, string propertyName);

    /// <summary>Operations on personal data: erasing a data subject by destroying their key (card P1.F16.6).</summary>
    /// <exception cref="NotSupportedException">The ObjectSpace has no keys: a non-persistent one, one of a middle-tier client, or a custom implementation.</exception>
    /// <remarks>Experimental (D-93, D-64). A default interface member, so an implementation outside this repository keeps compiling.</remarks>
    ISpoPersonalData PersonalData => throw new NotSupportedException();

    /// <summary>Returns the entity or view row with the given key: for an entity the tracked instance if there is one, otherwise it is loaded; for a view a fresh untracked instance.</summary>
    /// <typeparam name="T">An entity or view class of the model (card P1.F19.3); any other type fails with SPO1008.</typeparam>
    /// <param name="key">The key; a <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> or <see cref="long"/> converts implicitly.</param>
    /// <returns>The matching entity or view row, or null when the row is absent from the result. Database reads exclude soft-deleted rows.</returns>
    /// <exception cref="ArgumentException">The key does not fit the entity's or view's key.</exception>
    /// <remarks>For entities the identity map is looked at first; a hit runs no SQL. Experimental (D-64, D-80).</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside this model (SPO1008), or this ObjectSpace is discarded (SPO1015).</exception>
    [UnsupportedOSPlatform("browser")]
    T? GetObjectByKey<T>(SpoKeyValue key) where T : class;

    /// <summary>Returns the entity or view row with the given key; the async twin of <see cref="GetObjectByKey{T}(SpoKeyValue)"/>.</summary>
    /// <typeparam name="T">An entity or view class of the model (card P1.F19.3); any other type fails with SPO1008.</typeparam>
    /// <param name="key">The key; a <see cref="Guid"/>, <see cref="string"/>, <see cref="int"/> or <see cref="long"/> converts implicitly.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The matching entity or view row, or null when the row is absent from the result. Database reads exclude soft-deleted rows.</returns>
    /// <exception cref="ArgumentException">The key does not fit the entity's or view's key.</exception>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside this model (SPO1008), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    [SuppressMessage("ApiDesign", "RS0026", Justification = "The runtime overload takes a required Type and key. The generic overload takes a type argument and a key.")]
    [SuppressMessage("ApiDesign", "RS0027", Justification = "The runtime overload takes a required Type and key. The generic overload takes a type argument and a key.")]
    Task<T?> GetObjectByKeyAsync<T>(SpoKeyValue key, CancellationToken cancellationToken = default) where T : class;

    /// <summary>
    /// Returns the entities or view rows with the given keys, in the order of the keys: for each key what <see cref="GetObjectByKey{T}(SpoKeyValue)"/>
    /// returns, a key without a result left out. A key given twice has its result twice.
    /// </summary>
    /// <typeparam name="T">An entity or view class of the model; any other type fails with SPO1008.</typeparam>
    /// <param name="keys">The keys; the sequence is read once, before anything else.</param>
    /// <returns>The results; empty when no key has one.</returns>
    /// <exception cref="ArgumentException">A key does not fit the entity or view key. The built-in implementation checks all keys before reading rows.</exception>
    /// <remarks>
    /// The identity map is looked at first. The rows of all other keys are read with one statement, or one per chunk where the provider's
    /// parameter limit needs it; the default implementation of this member reads key by key. Experimental (D-64, D-96).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is null. The built-in implementation also refuses null elements.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside this model (SPO1008), or this ObjectSpace is discarded (SPO1015).</exception>
    [UnsupportedOSPlatform("browser")]
    IReadOnlyList<T> GetObjectsByKey<T>(IEnumerable<SpoKeyValue> keys) where T : class
    {
        ArgumentNullException.ThrowIfNull(keys);
        var results = new List<T>();
        foreach (var key in keys.ToArray())
            if (GetObjectByKey<T>(key) is { } found)
                results.Add(found);
        return results;
    }

    /// <summary>Returns the entities or view rows with the given keys; the async twin of <see cref="GetObjectsByKey{T}(IEnumerable{SpoKeyValue})"/>.</summary>
    /// <typeparam name="T">An entity or view class of the model; any other type fails with SPO1008.</typeparam>
    /// <param name="keys">The keys; the sequence is read once, before anything else.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The results; empty when no key has one.</returns>
    /// <exception cref="ArgumentException">A key does not fit the entity or view key. The built-in implementation checks all keys before reading rows.</exception>
    /// <remarks>Experimental (D-64, D-96).</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is null. The built-in implementation also refuses null elements.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is outside this model (SPO1008), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    async Task<IReadOnlyList<T>> GetObjectsByKeyAsync<T>(IEnumerable<SpoKeyValue> keys, CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(keys);
        var results = new List<T>();
        foreach (var key in keys.ToArray())
            if (await GetObjectByKeyAsync<T>(key, cancellationToken).ConfigureAwait(false) is { } found)
                results.Add(found);
        return results;
    }

    /// <summary>Starts a query for <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">A registered entity, view, or non-persistent type with a query source.</typeparam>
    /// <returns>
    /// A queryable that supports documented LINQ operations, including <c>Where</c>, <c>OrderBy</c>, <c>Skip</c> and <c>Take</c>.
    /// An unsupported query shape throws <c>SpoQueryNotSupportedException</c> (SPO1013) on execution.
    /// </returns>
    /// <remarks>
    /// Persistent entity results are tracked by default. An already tracked instance is returned as it is. Use <c>IncludeDeleted()</c>
    /// to include soft-deleted rows. Pending additions and deletions are excluded. View rows are untracked.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the non-persistent type has no applicable source (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    IQueryable<T> Query<T>() where T : class;

    /// <summary>Returns the object of this ObjectSpace for the row of <paramref name="obj"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="obj">An object of this ObjectSpace, a read-only object, or an object of another ObjectSpace.</param>
    /// <returns><paramref name="obj"/> itself when this ObjectSpace tracks it; otherwise the tracked object with the same key, read if it is not tracked yet.</returns>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The row no longer exists or is soft-deleted (SPO1021, <c>Key</c> is the key), or the object was never saved and has no row (SPO1090).</exception>
    /// <remarks>
    /// The way from a read-only object (<c>ReadOnly()</c>) or from another ObjectSpace's object to one that can be changed and saved here.
    /// The identity map is looked at first; a hit runs no statement. The object passed in is not changed. Experimental (D-64, D-118).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    [UnsupportedOSPlatform("browser")]
    T GetObject<T>(T obj) where T : SPOLiteObject;

    /// <summary>Returns the object of this ObjectSpace for the row of <paramref name="obj"/>; the async twin of <see cref="GetObject{T}(T)"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="obj">An object of this ObjectSpace, a read-only object, or an object of another ObjectSpace.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <inheritdoc cref="GetObject{T}(T)" path="/returns|/exception|/remarks"/>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    Task<T> GetObjectAsync<T>(T obj, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>Returns the first entity that matches the predicate, in key order, or null when no row matches.</summary>
    /// <typeparam name="T">A queryable type of the model: today an entity.</typeparam>
    /// <param name="predicate">The condition, in the subset <see cref="Query{T}"/> takes in <c>Where</c>; constants and captured values become parameters.</param>
    /// <returns>The entity, tracked exactly as a query result is, or null. Soft-deleted rows and entities pending delete are not found.</returns>
    /// <remarks>
    /// One statement, ordered by the key and limited to one row, so the answer is stable when several rows match. A predicate that
    /// only compares <c>Id</c> with a value looks in the identity map first and runs no statement on a hit. Anything outside the
    /// query subset is a <c>SpoQueryNotSupportedException</c> (SPO1013) that names the operator only; nothing is evaluated on the
    /// client. Objects that are only pending in memory are not searched. The predicate is translated once per expression shape.
    /// Experimental (D-64, D-80).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="predicate"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the non-persistent type has no applicable source (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="T:Frelis.SPO.Core.Query.SpoQueryNotSupportedException">The predicate cannot be translated.</exception>
    [UnsupportedOSPlatform("browser")]
    T? FindObject<T>(Expression<Func<T, bool>> predicate) where T : class;

    /// <summary>Returns the first entity that matches the predicate; the async twin of <see cref="FindObject{T}(Expression{Func{T, bool}})"/>.</summary>
    /// <typeparam name="T">A queryable type of the model: today an entity.</typeparam>
    /// <param name="predicate">The condition.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The entity, or null when no row matches.</returns>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="predicate"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the non-persistent type has no applicable source (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="T:Frelis.SPO.Core.Query.SpoQueryNotSupportedException">The predicate cannot be translated.</exception>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
#pragma warning disable RS0026 // P1.F5.1 (D-81): every async call takes an optional token; the overloads differ in a required parameter, so no call is ambiguous
    [SuppressMessage("ApiDesign", "RS0027", Justification = "The runtime overload takes a required Type and filter. The generic overload requires a type argument or a typed predicate.")]
    Task<T?> FindObjectAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken cancellationToken = default) where T : class;

    /// <summary>Returns the first entity that matches a <see cref="Query.SpoFilter"/>, in key order, or null when no row matches (card P1.F18.5b).</summary>
    /// <typeparam name="T">A queryable type of the model: today an entity.</typeparam>
    /// <param name="filter">
    /// The condition: built from a lambda, a text, a JSON tree or a stored filter, for <typeparamref name="T"/> or a class it derives from;
    /// context values are read from this ObjectSpace's context.
    /// </param>
    /// <returns>The entity, tracked exactly as a query result is, or null. Soft-deleted rows and entities pending delete are not found.</returns>
    /// <exception cref="ArgumentException">The filter was built for a class <typeparamref name="T"/> does not derive from.</exception>
    /// <remarks>
    /// The same statement and the same answer as <see cref="FindObject{T}(Expression{Func{T, bool}})"/> with the equivalent lambda. The
    /// filter is rendered once per <see cref="Query.SpoFilter.ShapeKey"/>; a filter that differs only in its constants reuses that plan,
    /// and its constants pass the same value checks. A filter that names a context value is rendered on every call. A filter that is only
    /// <c>Id == value</c> looks in the identity map first. A field the provider cannot compare exactly is <c>SPO1013</c>.
    /// Experimental (D-64, D-80).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="filter"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the non-persistent type has no applicable source (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="T:Frelis.SPO.Core.Query.SpoQueryNotSupportedException">The filter or query shape is unsupported.</exception>
    [UnsupportedOSPlatform("browser")]
    T? FindObject<T>(Query.SpoFilter filter) where T : class;

    /// <summary>Returns the first entity that matches a <see cref="Query.SpoFilter"/>; the async twin of <see cref="FindObject{T}(Query.SpoFilter)"/>.</summary>
    /// <typeparam name="T">A queryable type of the model: today an entity.</typeparam>
    /// <param name="filter">The condition.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The entity, or null when no row matches.</returns>
    /// <exception cref="ArgumentException">The filter was built for a class <typeparamref name="T"/> does not derive from.</exception>
    /// <remarks>Experimental (D-64, D-80).</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="filter"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The type is unavailable for queries (SPO1088), the non-persistent type has no applicable source (SPO1318), or this ObjectSpace is discarded (SPO1015).</exception>
    /// <exception cref="T:Frelis.SPO.Core.Query.SpoQueryNotSupportedException">The filter or query shape is unsupported.</exception>
    /// <exception cref="OperationCanceledException">The read was cancelled.</exception>
    [SuppressMessage("ApiDesign", "RS0027", Justification = "The runtime overload takes a required Type and filter. The generic overload requires a type argument or a typed predicate.")]
    Task<T?> FindObjectAsync<T>(Query.SpoFilter filter, CancellationToken cancellationToken = default) where T : class;
#pragma warning restore RS0026

    /// <summary>Loads a navigation of a tracked entity now: one statement. Explicit loading only; nothing loads when a navigation is read (D-58, D-63).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the navigation.</typeparam>
    /// <param name="entity">An entity this ObjectSpace tracks.</param>
    /// <param name="navigation">The navigation property, for example <c>o =&gt; o.Customer</c>: a reference, an inverse reference or a collection.</param>
    /// <remarks>
    /// Loading again replaces what was loaded: a collection is a fresh read-only snapshot. Rows go through the identity map, so a tracked
    /// instance keeps its in-memory values. Soft-deleted children are not loaded into a collection or inverse reference; a reference
    /// loads its target even when it is soft-deleted. An entity this ObjectSpace does not track fails with <c>SPO1035</c>, a property
    /// that is not a navigation with <c>SPO1013</c>.
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    void Load<T, TProperty>(T entity, Expression<Func<T, TProperty>> navigation) where T : SPOLiteObject;

    /// <summary>Loads a navigation of many tracked entities: one statement per batch of keys, not one per entity.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the navigation.</typeparam>
    /// <param name="entities">Entities this ObjectSpace tracks.</param>
    /// <param name="navigation">The navigation property.</param>
    /// <remarks>See <see cref="Load{T, TProperty}(T, Expression{Func{T, TProperty}})"/>; one entity that is not tracked fails the whole call before anything is read.</remarks>
    [UnsupportedOSPlatform("browser")]
    void Load<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> navigation) where T : SPOLiteObject;

#pragma warning disable RS0026 // P1.F5.1 (D-81): every async call takes an optional token; the overloads differ in a required parameter, so no call is ambiguous
    /// <summary>Loads a navigation of a tracked entity; the async twin of <see cref="Load{T, TProperty}(T, Expression{Func{T, TProperty}})"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the navigation.</typeparam>
    /// <param name="entity">An entity this ObjectSpace tracks.</param>
    /// <param name="navigation">The navigation property.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task LoadAsync<T, TProperty>(T entity, Expression<Func<T, TProperty>> navigation, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>Loads a navigation of many tracked entities; the async twin of <see cref="Load{T, TProperty}(IEnumerable{T}, Expression{Func{T, TProperty}})"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the navigation.</typeparam>
    /// <param name="entities">Entities this ObjectSpace tracks.</param>
    /// <param name="navigation">The navigation property.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task LoadAsync<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> navigation, CancellationToken cancellationToken = default) where T : SPOLiteObject;

#pragma warning restore RS0026

    /// <summary>Loads a delayed property of a tracked entity now: one statement for that object and property (card P1.F5e.1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the property.</typeparam>
    /// <param name="entity">An entity this ObjectSpace tracks.</param>
    /// <param name="property">The delayed property, for example <c>d =&gt; d.Scan</c>.</param>
    /// <remarks>
    /// Nothing is read for a property that is loaded, for one the code wrote since the load (its value is the code's own), or for an object that is new. The
    /// load obeys field access, the tenant and company filters, the read filter and the decryption of protected fields: a row the context may not read loads nothing,
    /// and a property the context may not read is SPO1169. An entity this ObjectSpace does not track fails with <c>SPO1035</c>, a property that is not a delayed
    /// property of the entity with <c>SPO1451</c>. Allowed also when the model loads explicitly only. Experimental (D-64).
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    void LoadDelayed<T, TProperty>(T entity, Expression<Func<T, TProperty>> property) where T : SPOLiteObject;

    /// <summary>Loads a delayed property of many tracked entities: one statement per batch of keys, not one per entity (card P1.F5e.1).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the property.</typeparam>
    /// <param name="entities">Entities this ObjectSpace tracks.</param>
    /// <param name="property">The delayed property.</param>
    /// <remarks>See <see cref="LoadDelayed{T, TProperty}(T, Expression{Func{T, TProperty}})"/>; one entity that is not tracked fails the whole call before anything is read. Experimental (D-64).</remarks>
    [UnsupportedOSPlatform("browser")]
    void LoadDelayed<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> property) where T : SPOLiteObject;

#pragma warning disable RS0026 // P1.F5.1 (D-81): every async call takes an optional token; the overloads differ in a required parameter, so no call is ambiguous
    /// <summary>Loads a delayed property of a tracked entity; the async twin of <see cref="LoadDelayed{T, TProperty}(T, Expression{Func{T, TProperty}})"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the property.</typeparam>
    /// <param name="entity">An entity this ObjectSpace tracks.</param>
    /// <param name="property">The delayed property.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task LoadDelayedAsync<T, TProperty>(T entity, Expression<Func<T, TProperty>> property, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>Loads a delayed property of many tracked entities; the async twin of <see cref="LoadDelayed{T, TProperty}(IEnumerable{T}, Expression{Func{T, TProperty}})"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <typeparam name="TProperty">The type of the property.</typeparam>
    /// <param name="entities">Entities this ObjectSpace tracks.</param>
    /// <param name="property">The delayed property.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task LoadDelayedAsync<T, TProperty>(IEnumerable<T> entities, Expression<Func<T, TProperty>> property, CancellationToken cancellationToken = default) where T : SPOLiteObject;
#pragma warning restore RS0026

    /// <summary>Whether the value of a delayed property is in memory: false while reading the property would load it, without loading it (card P1.F5e.1).</summary>
    /// <param name="obj">An object this ObjectSpace tracks; any other is SPO1012.</param>
    /// <param name="propertyName">The name of a persistent property of the object.</param>
    /// <returns>False for a delayed property that was not read, loaded or written; true for every other property, also for a delayed one the code wrote.</returns>
    /// <exception cref="ArgumentException"><paramref name="propertyName"/> is not a persistent property of the object.</exception>
    /// <remarks>Lets a user interface show a placeholder, or decide to load a column in advance. Experimental (D-64).</remarks>
    bool IsDelayedLoaded(SPOLiteObject obj, string propertyName);

    /// <summary>The children of a parent as a query: the data source of a lookup list such as "the employees of the selected company".</summary>
    /// <typeparam name="TParent">The parent entity type.</typeparam>
    /// <typeparam name="TChild">The child entity type.</typeparam>
    /// <param name="parent">The parent; only its key is used, it does not have to be tracked.</param>
    /// <param name="collection">The collection property (a <see cref="SpoCollection{T}"/>), for example <c>c =&gt; c.Orders</c>.</param>
    /// <returns>
    /// A query of the children filtered in SQL by the key their reference stores, like <see cref="Query{T}"/> and with the same soft-delete filter as a
    /// collection load. <c>Where</c>, <c>OrderBy</c>, <c>Select</c>, <c>Skip</c>, <c>Take</c> and the async terminals compose on it and run in SQL.
    /// Nothing is loaded into the navigation.
    /// </returns>
    IQueryable<TChild> Query<TParent, TChild>(TParent parent, Expression<Func<TParent, SpoCollection<TChild>>> collection)
        where TParent : SPOLiteObject where TChild : SPOLiteObject;

    /// <summary>Commits the pending changes of this ObjectSpace.</summary>
    /// <returns>The changes accepted by the commit. A root commit with nothing to save returns <see cref="SpoCommitResult.Empty"/>.</returns>
    /// <remarks>
    /// A persistent root saves to the database. Inside a transaction block its result is provisional until the block commits.
    /// A nested space merges into its parent. A non-persistent space accepts changes in memory.
    /// On a definite failure before the transaction commits, the database write is undone and changes stay pending.
    /// A rejected commit throws <c>SpoCommitRejectedException</c> (SPO1081). A nested conflict throws <c>SpoNestedConflictException</c> (SPO1315).
    /// A commit of uncertain outcome throws <c>SpoCommitUncertainException</c> (SPO1014) and discards the ObjectSpace.
    /// A failure in a post-commit hook throws <c>SpoAfterCommitException</c> (SPO1087) with the accepted changes.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The call was cancelled before the database commit started.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">This ObjectSpace is discarded or busy, the current hook or event does not permit the call, or another transaction deleted an updated row of a class without a version (SPO1021).</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoCommitRejectedException">A saving rule or hook rejected the changes.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoNestedConflictException">A nested change conflicts with the parent ObjectSpace.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoCommitUncertainException">The database commit outcome could not be determined. The ObjectSpace is discarded.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoAfterCommitException">A hook or notification failed after the changes were accepted. The exception includes the accepted changes.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoConcurrencyException">The row of a class with a version was changed or deleted by another transaction, also when the update itself checks no version.</exception>
    /// <exception cref="Exceptions.SpoConstraintViolationException">The provider reported a mapped constraint violation.</exception>
    /// <exception cref="Exceptions.SpoAccessDeniedException">The configured write policy denied a pending change.</exception>
    [UnsupportedOSPlatform("browser")]
    SpoCommitResult CommitChanges();

    /// <summary>Asynchronously commits the pending changes of this ObjectSpace.</summary>
    /// <inheritdoc cref="CommitChanges()" path="/returns|/remarks|/exception"/>
    /// <param name="cancellationToken">Cancels work before the database commit starts.</param>
    Task<SpoCommitResult> CommitChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Reads an object by its key and locks its row until the transaction ends (D-86).</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="mode">How the row is locked; <see cref="SpoLockMode.None"/> reads without a lock.</param>
    /// <param name="wait">The longest wait for a row another transaction has locked; null means the lock wait of the block (or of the model).</param>
    /// <returns>The object, or null when there is no such row or it is soft-deleted.</returns>
    /// <remarks>
    /// <para>Only inside a block of <c>ExecuteInTransaction</c> or inside <c>OnSavingServer</c>, where a transaction is open;
    /// anywhere else it is refused (SPO1112), because a lock would be gone before the caller could use it.</para>
    /// <para>For an object the ObjectSpace already tracks: one without changes is refreshed from the locked row; one with changes
    /// keeps them when the row still has the version the object was read with, and the call throws <c>SpoConcurrencyException</c>
    /// (SPO1017) when it has not, never dropping a change silently; one the running block wrote is only locked.</para>
    /// <para>A row that stays locked longer than the wait fails the call with the database's lock error; the transaction stays
    /// usable. SQLite has no row locks: the block already holds the database write lock. A provider that cannot lock rows refuses
    /// the call (SPO1001). Experimental (D-64).</para>
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    T? GetForUpdate<T>(SpoKeyValue key, SpoLockMode mode, SpoLockWait? wait = null) where T : SPOLiteObject;

    /// <summary>Reads an object by its key and locks its row; the async twin of <see cref="GetForUpdate{T}"/>.</summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="mode">How the row is locked.</param>
    /// <param name="wait">The longest wait for a locked row; null means the lock wait of the block (or of the model).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The object, or null when there is no such row or it is soft-deleted.</returns>
    /// <remarks>Experimental (D-64).</remarks>
    Task<T?> GetForUpdateAsync<T>(SpoKeyValue key, SpoLockMode mode, SpoLockWait? wait = null, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <summary>Starts a series of a sequential property at a number: the next save of the series takes <paramref name="next"/> (D-87).</summary>
    /// <param name="series">The series, from the generated <c>&lt;Property&gt;Series(…)</c> helper of the entity class.</param>
    /// <param name="next">The number the next save takes; at least 1.</param>
    /// <remarks>
    /// <para>An administrative call. Only upward: the call fails (SPO1127) when a stored row of the series already has this number
    /// or a higher one, or the counter is already at or past it. A counter is never lowered.</para>
    /// <para>One statement, safe against a saver of the same series at work: the counter is compared on its locked row. It runs in
    /// its own transaction, or in the block of <c>ExecuteInTransaction</c> it is called in. Experimental (D-64).</para>
    /// </remarks>
    /// <exception cref="ArgumentException">The series does not name a sequential property of the model, or its values do not fit the series fields.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="next"/> is below 1, or above what an <see cref="int"/> number holds.</exception>
    [UnsupportedOSPlatform("browser")]
    void SetNextNumber(SpoSeries series, long next);

    /// <summary>Starts a series of a sequential property at a number; the async twin of <see cref="SetNextNumber"/>.</summary>
    /// <param name="series">The series.</param>
    /// <param name="next">The number the next save takes; at least 1.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>Experimental (D-64).</remarks>
    Task SetNextNumberAsync(SpoSeries series, long next, CancellationToken cancellationToken = default);

    /// <summary>Opens a scope in which a new object may carry a sequential number the application supplies, as in an import (D-87).</summary>
    /// <returns>The scope; disposing it ends it. Scopes may be nested.</returns>
    /// <remarks>
    /// <para>An administrative call. While the scope is open, a number that is set on a new object is written as given. The commit
    /// raises the counter of the series past the highest supplied number, and the objects of the series without a number get the
    /// numbers behind it, in the same statement.</para>
    /// <para>A supplied number below the counter fills a hole; only the unique index guards it, so a number that is in use is the
    /// unique violation that names the index. A stored object's number still never changes. Experimental (D-64).</para>
    /// </remarks>
    IDisposable AcceptSuppliedNumbers();

#pragma warning disable RS0026 // D-87: the four forms differ in the type of the number, so no call is ambiguous
    /// <summary>Compares the counters of a sequential property with the stored numbers, and repairs them when asked (D-87).</summary>
    /// <typeparam name="T">The entity class.</typeparam>
    /// <param name="property">The sequential property, as <c>x =&gt; x.Number</c>.</param>
    /// <param name="repair">True raises every counter that is behind its numbers past the highest stored number.</param>
    /// <returns>The series whose counter is behind (or was repaired), and those that have numbers and no counter yet.</returns>
    /// <remarks>
    /// An administrative call. It reads every series of the property (one grouped query) and its counters. A repair never lowers
    /// a counter and is safe against a saver at work; it runs in its own transaction, or in the block it is called in. An all-tenants system
    /// ObjectSpace is refused (<c>SPO1172</c>), with or without <paramref name="repair"/>: counters are per tenant. Experimental (D-64).
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="property"/> is not a sequential property of <typeparamref name="T"/>.</exception>
    [UnsupportedOSPlatform("browser")]
    SpoNumberCheck CheckNumbers<T>(Expression<Func<T, long>> property, bool repair = false) where T : SPOLiteObject;

    /// <inheritdoc cref="CheckNumbers{T}(Expression{Func{T, long}}, bool)"/>
    [UnsupportedOSPlatform("browser")]
    SpoNumberCheck CheckNumbers<T>(Expression<Func<T, long?>> property, bool repair = false) where T : SPOLiteObject;

    /// <inheritdoc cref="CheckNumbers{T}(Expression{Func{T, long}}, bool)"/>
    [UnsupportedOSPlatform("browser")]
    SpoNumberCheck CheckNumbers<T>(Expression<Func<T, int>> property, bool repair = false) where T : SPOLiteObject;

    /// <inheritdoc cref="CheckNumbers{T}(Expression{Func{T, long}}, bool)"/>
    [UnsupportedOSPlatform("browser")]
    SpoNumberCheck CheckNumbers<T>(Expression<Func<T, int?>> property, bool repair = false) where T : SPOLiteObject;

    /// <summary>Compares the counters of a sequential property with the stored numbers; the async twin of <see cref="CheckNumbers{T}(Expression{Func{T, long}}, bool)"/>.</summary>
    /// <typeparam name="T">The entity class.</typeparam>
    /// <param name="property">The sequential property, as <c>x =&gt; x.Number</c>.</param>
    /// <param name="repair">True raises every counter that is behind its numbers.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The series whose counter is behind (or was repaired), and those that have numbers and no counter yet.</returns>
    /// <remarks>Experimental (D-64).</remarks>
    Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, long>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <inheritdoc cref="CheckNumbersAsync{T}(Expression{Func{T, long}}, bool, CancellationToken)"/>
    Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, long?>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <inheritdoc cref="CheckNumbersAsync{T}(Expression{Func{T, long}}, bool, CancellationToken)"/>
    Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, int>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject;

    /// <inheritdoc cref="CheckNumbersAsync{T}(Expression{Func{T, long}}, bool, CancellationToken)"/>
    Task<SpoNumberCheck> CheckNumbersAsync<T>(Expression<Func<T, int?>> property, bool repair = false, CancellationToken cancellationToken = default) where T : SPOLiteObject;
#pragma warning restore RS0026

#pragma warning disable RS0026 // D-86: the four forms differ in the block's delegate type, so no call is ambiguous
    /// <summary>
    /// Reads with the application's own SQL (D-136, card P1.F21.1; experimental, D-64). <b>Raw SQL is a trust boundary:</b> the text is the
    /// application's and is trusted; every <c>{hole}</c> of the interpolated string is a parameter, and an identifier only gets in as a
    /// <see cref="SpoSqlIdentifier"/> made by <see cref="SpoSql"/>.
    /// </summary>
    /// <typeparam name="T">A scalar type (see <see cref="ISpoSqlQuery{T}"/>); the statement returns one column.</typeparam>
    /// <param name="sql">The interpolated SQL.</param>
    /// <returns>The query; it runs when a terminal is called.</returns>
    /// <remarks>
    /// Raw SQL sees the stored formats, not the CLR types. It reaches soft-deleted rows. In tenant mode, company mode, with a registered query
    /// filter, a named global filter or field access it is refused (<c>SPO1180</c>): it would go around them.
    /// </remarks>
    ISpoSqlQuery<T> SqlQuery<T>(ref SpoSqlInterpolatedStringHandler sql);

    /// <summary>Reads with the application's own SQL whose text is built at run time, with its values as named parameters (<c>@name</c>).</summary>
    /// <typeparam name="T">A scalar type.</typeparam>
    /// <param name="sql">The SQL text; the application's, trusted. Values never go into it.</param>
    /// <param name="parameters">The values by name; every name the text uses has one and every value is used.</param>
    /// <returns>The query; it runs when a terminal is called.</returns>
    ISpoSqlQuery<T> SqlQuery<T>(string sql, SpoSqlParameters parameters);

    /// <summary>Like <see cref="SqlQuery{T}(ref SpoSqlInterpolatedStringHandler)"/>, with the options of the call (card P1.F21.3a).</summary>
    /// <typeparam name="T">A scalar type or a <c>[SpoSqlResult]</c> type.</typeparam>
    /// <param name="sql">The interpolated SQL.</param>
    /// <param name="options">What the call accepts and the tables it reads.</param>
    /// <returns>The query.</returns>
    ISpoSqlQuery<T> SqlQuery<T>(ref SpoSqlInterpolatedStringHandler sql, SpoSqlOptions options);

    /// <summary>Like <see cref="SqlQuery{T}(string, SpoSqlParameters)"/>, with the options of the call (card P1.F21.3a).</summary>
    /// <typeparam name="T">A scalar type or a <c>[SpoSqlResult]</c> type.</typeparam>
    /// <param name="sql">The SQL text; the application's, trusted.</param>
    /// <param name="parameters">The values by name.</param>
    /// <param name="options">What the call accepts and the tables it reads.</param>
    /// <returns>The query.</returns>
    ISpoSqlQuery<T> SqlQuery<T>(string sql, SpoSqlParameters parameters, SpoSqlOptions options);

    /// <summary>
    /// Changes data with the application's own SQL (D-120 (4), card P1.F22.4; experimental, D-64). <b>Raw SQL is a trust boundary:</b> the text
    /// is the application's; every <c>{hole}</c> is a parameter; an identifier only gets in as a <see cref="SpoSqlIdentifier"/>.
    /// </summary>
    /// <param name="sql">One <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c> or <c>MERGE</c> statement (or a <c>WITH</c> that leads to one).</param>
    /// <param name="options">What the call accepts and the classes it changes; <see langword="null"/> accepts nothing.</param>
    /// <returns>The number of rows affected.</returns>
    /// <remarks>
    /// Runs at once, in the open transaction block or in a transaction of its own; it is never part of <c>CommitChanges</c> and never retried.
    /// It does not stamp versions or modified columns and does not refresh tracked objects: an object loaded before it may be stale, and its
    /// next commit can fail with the concurrency error. A second statement, a schema statement and anything the guard cannot read with
    /// certainty are refused (<c>SPO1180</c>), as is a model that enforces tenant or company mode, query filters, global filters, field
    /// access or a write gate unless the call accepts an unfiltered write. Soft-deleted rows are reached.
    /// An uncertain standalone commit throws <c>SpoCommitUncertainException</c> (SPO1014). Verify the stored data before sending
    /// the statement again. The space stays usable when it can replace its connection and no open child or linked space is borrowing it.
    /// A remote ObjectSpace refuses this operation (SPO1216).
    /// </remarks>
    int ExecuteSql(ref SpoSqlInterpolatedStringHandler sql, SpoSqlWriteOptions? options = null);

    /// <summary>Like <see cref="ExecuteSql(ref SpoSqlInterpolatedStringHandler, SpoSqlWriteOptions?)"/>, with the text built at run time and its values as named parameters (<c>@name</c>).</summary>
    /// <param name="sql">The SQL text; the application's. Values never go into it.</param>
    /// <param name="parameters">The values by name; every name the text uses has one and every value is used.</param>
    /// <param name="options">What the call accepts and the classes it changes.</param>
    /// <returns>The number of rows affected.</returns>
    /// <inheritdoc cref="ExecuteSql(ref SpoSqlInterpolatedStringHandler, SpoSqlWriteOptions)" path="/remarks"/>
    int ExecuteSql(string sql, SpoSqlParameters parameters, SpoSqlWriteOptions? options = null);

    /// <summary>The async twin of <see cref="ExecuteSql(ref SpoSqlInterpolatedStringHandler, SpoSqlWriteOptions?)"/>.</summary>
    /// <param name="sql">The interpolated SQL.</param>
    /// <param name="options">What the call accepts and the classes it changes.</param>
    /// <param name="cancellationToken">Cancels before the statement is sent.</param>
    /// <returns>The number of rows affected.</returns>
    /// <inheritdoc cref="ExecuteSql(ref SpoSqlInterpolatedStringHandler, SpoSqlWriteOptions)" path="/remarks"/>
    Task<int> ExecuteSqlAsync(SpoSqlInterpolatedStringHandler sql, SpoSqlWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>The async twin of <see cref="ExecuteSql(string, SpoSqlParameters, SpoSqlWriteOptions?)"/>.</summary>
    /// <param name="sql">The SQL text; the application's.</param>
    /// <param name="parameters">The values by name.</param>
    /// <param name="options">What the call accepts and the classes it changes.</param>
    /// <param name="cancellationToken">Cancels before the statement is sent.</param>
    /// <returns>The number of rows affected.</returns>
    /// <inheritdoc cref="ExecuteSql(string, SpoSqlParameters, SpoSqlWriteOptions)" path="/remarks"/>
    Task<int> ExecuteSqlAsync(string sql, SpoSqlParameters parameters, SpoSqlWriteOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Runs a block of work in one database transaction: all of it is committed, or none of it (D-86).</summary>
    /// <param name="block">The work. Normal completion commits the transaction. An exception rolls it back and propagates, with recognized provider errors mapped to typed exceptions.</param>
    /// <param name="options">The options of this block; null means the defaults of the model.</param>
    /// <param name="cancellationToken">Cancels the block before it starts and before its commit; the commit itself is never cancelled (D-29).</param>
    /// <remarks>
    /// <para>Every call of this ObjectSpace inside the block runs in the block's transaction. A <c>CommitChanges</c> inside it writes
    /// at once, behind a savepoint of its own: when it fails, only its own statements are undone and the block goes on. Other
    /// connections see the rows when the block has committed.</para>
    /// <para>A block inside a block is a savepoint: its exception undoes its own writes and passes on, and the outer block decides
    /// what happens next.</para>
    /// <para>A commit of the block whose outcome is unknown is <c>SpoCommitUncertainException</c> (SPO1014); the ObjectSpace can then
    /// no longer be used. A provider without savepoints refuses the block (<c>SPO1001</c>). Calling this from a hook or an event
    /// handler is refused (SPO1085). Experimental (D-64).</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="block"/> is null.</exception>
    /// <exception cref="ObjectDisposedException">This ObjectSpace is disposed.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoObjectSpaceException">The current ObjectSpace state, mode or transaction options do not allow this block.</exception>
    /// <exception cref="OperationCanceledException">The block was cancelled before its database commit started or before a nested block released its savepoint.</exception>
    /// <exception cref="Providers.SpoCapabilityMissingException">The provider does not support savepoints or the requested isolation control.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoCommitUncertainException">The database commit outcome could not be determined. The ObjectSpace is discarded.</exception>
    /// <exception cref="T:Frelis.SPO.Core.ObjectSpace.SpoAfterCommitException">A hook or notification failed after the block committed. The exception includes the accepted changes.</exception>
    /// <exception cref="Exceptions.SpoConstraintViolationException">The provider reported a mapped constraint violation.</exception>
    /// <exception cref="Exceptions.SpoTransientLockException">A mapped transient lock error escaped the block after any configured retries.</exception>
    /// <exception cref="Exceptions.SpoTransientException">A mapped transient database error escaped the block after any configured retries.</exception>
    [UnsupportedOSPlatform("browser")]
    void ExecuteInTransaction(Action<ISpoTransactionScope> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Runs a block of work in one database transaction and returns the block's value; see <see cref="ExecuteInTransaction(Action{ISpoTransactionScope}, SpoTransactionOptions?, CancellationToken)"/>.</summary>
    /// <typeparam name="TResult">The type of the block's value.</typeparam>
    /// <param name="block">The work. Normal completion commits the transaction. An exception rolls it back and propagates, with recognized provider errors mapped to typed exceptions.</param>
    /// <param name="options">The options of this block; null means the defaults of the model.</param>
    /// <param name="cancellationToken">Cancels the block before it starts and before its commit.</param>
    /// <returns>What the block returned, after the commit.</returns>
    /// <remarks>Experimental (D-64).</remarks>
    /// <inheritdoc cref="ExecuteInTransaction(Action{ISpoTransactionScope}, SpoTransactionOptions?, CancellationToken)" path="/exception"/>
    [UnsupportedOSPlatform("browser")]
    TResult ExecuteInTransaction<TResult>(Func<ISpoTransactionScope, TResult> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Runs a block of work in one database transaction; the async twin of <see cref="ExecuteInTransaction(Action{ISpoTransactionScope}, SpoTransactionOptions?, CancellationToken)"/>.</summary>
    /// <param name="block">The work. Normal completion commits the transaction. An exception rolls it back and propagates, with recognized provider errors mapped to typed exceptions.</param>
    /// <param name="options">The options of this block; null means the defaults of the model.</param>
    /// <param name="cancellationToken">Cancels the block before it starts and before its commit; the commit itself is never cancelled (D-29).</param>
    /// <remarks>Experimental (D-64).</remarks>
    /// <inheritdoc cref="ExecuteInTransaction(Action{ISpoTransactionScope}, SpoTransactionOptions?, CancellationToken)" path="/exception"/>
    Task ExecuteInTransactionAsync(Func<ISpoTransactionScope, Task> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Runs a block of work in one database transaction and returns the block's value; the async twin of <see cref="ExecuteInTransaction{TResult}"/>.</summary>
    /// <typeparam name="TResult">The type of the block's value.</typeparam>
    /// <param name="block">The work. Normal completion commits the transaction. An exception rolls it back and propagates, with recognized provider errors mapped to typed exceptions.</param>
    /// <param name="options">The options of this block; null means the defaults of the model.</param>
    /// <param name="cancellationToken">Cancels the block before it starts and before its commit.</param>
    /// <returns>What the block returned, after the commit.</returns>
    /// <remarks>Experimental (D-64).</remarks>
    /// <inheritdoc cref="ExecuteInTransaction(Action{ISpoTransactionScope}, SpoTransactionOptions?, CancellationToken)" path="/exception"/>
    Task<TResult> ExecuteInTransactionAsync<TResult>(Func<ISpoTransactionScope, Task<TResult>> block, SpoTransactionOptions? options = null, CancellationToken cancellationToken = default);
#pragma warning restore RS0026
}
