namespace Frelis.SPO.Abstractions.Providers;

/// <summary>A provider transaction. Disposing it without a commit rolls it back.</summary>
/// <remarks>New members are added only with default implementations (D-64).</remarks>
public interface ISpoTransaction : IDisposable, IAsyncDisposable
{
    /// <summary>Makes all changes of the transaction permanent.</summary>
    void Commit();

    /// <summary>Makes all changes of the transaction permanent.</summary>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task CommitAsync(CancellationToken cancellationToken);

    /// <summary>Discards all changes of the transaction.</summary>
    void Rollback();

    /// <summary>Discards all changes of the transaction.</summary>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task RollbackAsync(CancellationToken cancellationToken);

    /// <summary>The isolation level this transaction runs at, when the provider knows it without asking the database; null otherwise (D-86).</summary>
    /// <remarks>The default implementation returns null.</remarks>
    ObjectSpace.SpoIsolationLevel? Isolation => null;

    /// <summary>Creates a savepoint: a point inside the transaction that later work can be rolled back to (D-86).</summary>
    /// <param name="savepoint">The savepoint; the provider renders its <see cref="SpoSavepoint.Name"/> and nothing else.</param>
    /// <remarks>
    /// The default implementation throws <see cref="SpoCapabilityMissingException"/>; a provider that declares
    /// <see cref="SpoCapability.Savepoints"/> implements all six savepoint members.
    /// </remarks>
    void CreateSavepoint(SpoSavepoint savepoint) => throw new SpoCapabilityMissingException(SpoCapability.Savepoints, GetType().Name);

    /// <summary>Creates a savepoint; the async twin of <see cref="CreateSavepoint"/>.</summary>
    /// <param name="savepoint">The savepoint.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task CreateSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken) =>
        throw new SpoCapabilityMissingException(SpoCapability.Savepoints, GetType().Name);

    /// <summary>Ends a savepoint and keeps what was written since it was created; the transaction decides whether that work is committed.</summary>
    /// <param name="savepoint">The innermost open savepoint.</param>
    /// <remarks>A database without a release statement does nothing here.</remarks>
    void ReleaseSavepoint(SpoSavepoint savepoint) => throw new SpoCapabilityMissingException(SpoCapability.Savepoints, GetType().Name);

    /// <summary>Ends a savepoint and keeps its work; the async twin of <see cref="ReleaseSavepoint"/>.</summary>
    /// <param name="savepoint">The innermost open savepoint.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task ReleaseSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken) =>
        throw new SpoCapabilityMissingException(SpoCapability.Savepoints, GetType().Name);

    /// <summary>Discards what was written since the savepoint was created and ends the savepoint; the transaction stays open and usable.</summary>
    /// <param name="savepoint">The innermost open savepoint.</param>
    /// <remarks>A failure is not swallowed: the caller must know that the transaction can no longer be trusted.</remarks>
    void RollbackToSavepoint(SpoSavepoint savepoint) => throw new SpoCapabilityMissingException(SpoCapability.Savepoints, GetType().Name);

    /// <summary>Discards the work since the savepoint and ends it; the async twin of <see cref="RollbackToSavepoint"/>.</summary>
    /// <param name="savepoint">The innermost open savepoint.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    Task RollbackToSavepointAsync(SpoSavepoint savepoint, CancellationToken cancellationToken) =>
        throw new SpoCapabilityMissingException(SpoCapability.Savepoints, GetType().Name);
}
