namespace Frelis.SPO.Core.Diagnostics;

/// <summary>The events of <see cref="ISpoTrace"/>, each with a stable number: a number is never reused or given another meaning.</summary>
/// <remarks>Experimental: later steps add events; the numbers below stay.</remarks>
public enum SpoTraceEvent
{
    /// <summary>A statement is about to be sent (<see cref="ISpoTrace.CommandStart"/>).</summary>
    CommandStart = 1000,

    /// <summary>The first row of a reading statement arrived (<see cref="ISpoTrace.FirstRow"/>).</summary>
    FirstRow = 1001,

    /// <summary>A statement ended without an error (<see cref="ISpoTrace.CommandFinish"/>).</summary>
    CommandFinish = 1002,

    /// <summary>A statement failed (<see cref="ISpoTrace.Error"/>).</summary>
    CommandFailed = 1003,

    /// <summary>A commit wrote its changes (<see cref="ISpoTrace.Commit"/>): counts per operation and the duration. Not raised inside a transaction block, which commits later.</summary>
    CommitFinished = 1100,

    /// <summary>A commit did not commit (<see cref="ISpoTrace.Commit"/>): the phase, FrankenSPO's error code and the exception type. A cancelled call is not a failure and raises nothing.</summary>
    CommitFailed = 1101,

    /// <summary>The trace implementation threw during an earlier call; reported once, on the next call (<see cref="ISpoTrace.Error"/>).</summary>
    TraceFailed = 1900,

    /// <summary>An ObjectSpace was disposed with changes that were never committed (<see cref="ISpoTrace.Message"/>).</summary>
    ChangesDiscarded = 2000,

    /// <summary>A raw SQL read that went around the model's row rules because the call accepted it explicitly (card P1.F21.3a); the message has the reason and a hash of the statement, never a value.</summary>
    RawUnfiltered = 2100,

    /// <summary>A role name of an external identity matches no role of the tenant and grants nothing (card P1.F14.3); the message has the name only (<see cref="ISpoTrace.Message"/>).</summary>
    SecurityRoleUnknown = 2200,

    /// <summary>A stored rule cannot be read and grants nothing (card P1.F14.4); the message names the reason, the table and the role, never a value of the rule (<see cref="ISpoTrace.Message"/>).</summary>
    SecurityRuleBroken = 2201,

    /// <summary>
    /// A security change sink or another after-commit hook threw after a credential or security change was committed (CR-23). The change is durable and is not
    /// retried or undone; the call that made it still returns its committed result. The message names the number of failures and their exception types,
    /// never a message or a value (<see cref="ISpoTrace.Message"/>).
    /// </summary>
    SecurityChangeSinkFailed = 2202,

    /// <summary>The root keys of the tenants are stored in the database without a server key, so a copy of the database reveals the data they protect (card P1.F16.3c); said once at every start, with no tenant or key in the message (<see cref="ISpoTrace.Message"/>).</summary>
    TenantKeysUnprotected = 2300,

    /// <summary>
    /// One ObjectSpace ran the same reading statement more often than <c>RepeatedStatementThreshold</c> allows (card P1.F5e.3, D-105 (2)); said once for
    /// that statement in that ObjectSpace (<see cref="ISpoTrace.Message"/>). The message has the count, the entity, the cause when it is known (the
    /// association of a lazy load, or the delayed property) and the statement text with parameter markers, never a value.
    /// </summary>
    RepeatedStatement = 2400,

    /// <summary>A statement took longer than the layer's slow-statement threshold (Warning; card P1.F23.3). The line names the duration, the operation, the entity and the SQL text without values.</summary>
    SlowStatement = 2401,

    /// <summary>A data layer logs parameter values (<c>LogParameterValues</c>, card P1.F23.4); said once for the layer, at its first connection (<see cref="ISpoTrace.Message"/>).</summary>
    ParameterValuesLogged = 2402,

    /// <summary>A read or a commit failed with a transient error and is tried again (Warning; card P1.F23.6). The line names the attempt, the delay and the error code, never the error's text.</summary>
    RetryAttempt = 2403,

    /// <summary>A view opted out of row and field rules with <c>[SpoViewUnrestricted]</c> (card P1.F19.4, D-100); logged once at activation with the view name and reason.</summary>
    ViewUnrestricted = 2500,

    /// <summary>A commit removed a file row and its content could not be deleted from its store, so it stays as an orphan (card P1.F5d.5a); the message has the file's id, class and store (<see cref="ISpoTrace.Message"/>).</summary>
    FileContentNotDeleted = 2600,

    /// <summary>A declared column default differs from the catalog in CheckOnly mode. The warning identifies the table and column.</summary>
    ColumnDefaultDiffers = 2700,
}
