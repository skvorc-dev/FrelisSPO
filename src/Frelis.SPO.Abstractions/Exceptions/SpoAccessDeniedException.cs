using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Exceptions;

/// <summary>
/// Thrown when a commit is denied: a write gate or a built-in write rule refused one of its changes (D-88, card P1.F10.8, SPO1168); and when a read of a class is
/// denied because the execution context holds no read grant for the class at all (D-178 (1), card P1.F14.6; <see cref="Operation"/> is
/// <see cref="SpoWriteOperation.Read"/>, the reason <see cref="TypeNotGranted"/>).
/// </summary>
/// <remarks>
/// <para>A denied read is refused before any statement and leaves the ObjectSpace as it was. Rows that a granted rule's criteria leave out are never an error:
/// they are not there. A reference or an include of a class without a read grant loads no object instead.</para>
/// The whole commit failed inside its transaction, before its first statement: the transaction was rolled back, nothing was written
/// and the objects stay tracked as they were (D-123), so the application can correct them and commit again. The message names the
/// entity class, the operation and the reason code only, never keys or values. A reason code that starts with <c>spo.</c> is one of
/// the built-in rules (the constants of this class); any other is the code a registered <see cref="ISpoWriteGate"/> gave.
/// Experimental (D-64).
/// </remarks>
public sealed class SpoAccessDeniedException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1168";

    /// <summary>
    /// Built-in rule: a reference that the commit sets or changes points to a row the execution context cannot read (hidden by a query
    /// filter or by the company scope, or not there at all; the two are not told apart, so a hidden row cannot be probed).
    /// </summary>
    public const string ReferenceNotReadable = "spo.reference-not-readable";

    /// <summary>
    /// Built-in rule: an update or delete of a row the query filter of that operation does not let through, judged on the values the
    /// object was loaded with, or an update whose new values would move the row out of that filter.
    /// </summary>
    public const string RowFilter = "spo.row-filter";

    /// <summary>Built-in rule of company mode: the row would get a company that is not active, or a company other than its owner's.</summary>
    public const string Company = "spo.company";

    /// <summary>Built-in rule of field access (card P1.F10.9): the commit writes a field the context may not write.</summary>
    public const string FieldNotGranted = "spo.field-not-granted";

    /// <summary>
    /// A read of a class for which the execution context holds no read grant at all: no rule of any of its roles names the class (D-178 (1), card P1.F14.6).
    /// The operation is <see cref="SpoWriteOperation.Read"/>.
    /// </summary>
    public const string TypeNotGranted = "spo.type-not-granted";

    /// <summary>A denied read of <paramref name="entity"/>: the context holds no read grant for the class (<see cref="TypeNotGranted"/>).</summary>
    internal SpoAccessDeniedException(string entity)
        : base(AbstractionsMessages.ReadDenied(entity, TypeNotGranted))
    {
        Entity = entity;
        Operation = SpoWriteOperation.Read;
        ReasonCode = TypeNotGranted;
    }

    internal SpoAccessDeniedException(string entity, SpoWriteOperation operation, string reasonCode, SpoDenialExplanation? explanation = null)
        : base(AbstractionsMessages.AccessDenied(entity, operation.ToString(), reasonCode))
    {
        Entity = entity;
        Operation = operation;
        ReasonCode = reasonCode;
        Explanation = explanation;
    }

    // The audit writer uses the refused row's scope without adding application data to the public error.
    internal Guid? RowCompany { get; init; }

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The entity class name of the object whose change was denied, or of the class whose read was denied.</summary>
    public string Entity { get; }

    /// <summary>What the commit was about to do to the object; <see cref="SpoWriteOperation.Read"/> for a denied read.</summary>
    public SpoWriteOperation Operation { get; }

    /// <summary>The reason code: a built-in one (<c>spo.…</c>) or the one the write gate gave.</summary>
    public string ReasonCode { get; }

    /// <summary>Structured explanation of why the security write gate denied the change, or null when no explanation was attached.</summary>
    public SpoDenialExplanation? Explanation { get; }
}
