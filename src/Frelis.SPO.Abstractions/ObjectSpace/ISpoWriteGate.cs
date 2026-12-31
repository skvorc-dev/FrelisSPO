using Frelis.SPO.Abstractions.Metadata;

namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// Decides whether one change of a commit is allowed, seeing the object with its original and its new values (the write gate, D-88,
/// card P1.F10.8; experimental, D-64).
/// </summary>
/// <remarks>
/// Registered with <c>SpoDataLayerOptions.UseWriteGate</c>; several gates all have to allow. A commit asks the gates inside its
/// transaction, after the sequential numbers and <c>OnSavingServer</c> and before its first statement, once per object it inserts,
/// updates, deletes, restores or purges. A denial fails the whole commit with <c>SpoAccessDeniedException</c> (<c>SPO1168</c>): the
/// transaction is rolled back, nothing is written and the objects stay tracked as they were, as after any failed commit. A gate that
/// throws fails the commit the same way, with its own exception. A gate must not change the object or call its ObjectSpace, and must
/// not keep the entry beyond the call. A system ObjectSpace does not ask the gates.
/// </remarks>
public interface ISpoWriteGate
{
    /// <summary>Whether <paramref name="change"/> is allowed in <paramref name="context"/>.</summary>
    /// <param name="change">The object, what the commit does to it, and its changed properties; valid only during the call.</param>
    /// <param name="context">The ObjectSpace's execution context.</param>
    /// <returns><see cref="SpoGateResult.Allow"/>, or <see cref="SpoGateResult.Deny(string)"/> with the gate's reason code.</returns>
    SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context);

    /// <summary>
    /// Whether an administrative call on the counters of <paramref name="type"/> is allowed in <paramref name="context"/> (card P1.F10.11).
    /// </summary>
    /// <param name="type">The class whose series the call works on.</param>
    /// <param name="operation">What the call is; today always <see cref="SpoOperation.AdministerNumbers"/>.</param>
    /// <param name="context">The ObjectSpace's execution context.</param>
    /// <returns><see cref="SpoGateResult.Allow"/> to let the call run; the default implementation denies.</returns>
    /// <remarks>
    /// Asked when an ObjectSpace that is not a system ObjectSpace makes an administrative number call in a model with tenant mode,
    /// company mode or a write gate; every gate has to allow, and without any gate such a call is refused (<c>SPO1176</c>). The call
    /// works on the series of the ObjectSpace's own tenant and company whatever the answer. A gate must not call the ObjectSpace.
    /// </remarks>
    SpoGateResult CheckAdministration(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) => default;
}
