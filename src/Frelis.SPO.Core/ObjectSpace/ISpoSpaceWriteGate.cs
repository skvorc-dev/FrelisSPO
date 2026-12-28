using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// A write gate that also gets the ObjectSpace and the row's company (card P1.F14.7): the internal twin of <see cref="ISpoWriteGate"/>,
/// as <see cref="ISpoSpaceQueryFilter"/> and <see cref="ISpoSpaceFieldAccess"/> are for filters and field access.
/// </summary>
/// <remarks>
/// Space-aware write gates run ahead of the built-in row-filter and field-grant checks so the security package can attach a structured
/// <see cref="Abstractions.Exceptions.SpoDenialExplanation"/> to every security write denial.
/// </remarks>
internal interface ISpoSpaceWriteGate : ISpoWriteGate
{
    /// <summary>Whether this internal gate also validates data invariants for system writes.</summary>
    bool CheckSystemWrites => false;

    /// <summary>
    /// Whether <paramref name="change"/> is allowed in <paramref name="context"/> for <paramref name="space"/>.
    /// </summary>
    /// <param name="change">The object, what the commit does to it, and its changed properties.</param>
    /// <param name="context">The ObjectSpace's execution context.</param>
    /// <param name="space">The ObjectSpace committing the change.</param>
    /// <param name="companyId">The row's target company in company mode (for company-owned classes), or null.</param>
    /// <param name="originalCompanyId">The row's original company on update/delete/restore/purge in company mode, or null on insert or non-company-owned classes.</param>
    /// <returns><see cref="SpoGateResult.Allow"/>, or <see cref="SpoGateResult.Deny(string, Abstractions.Exceptions.SpoDenialExplanation)"/>.</returns>
    SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context, ISpoObjectSpace space, Guid? companyId, Guid? originalCompanyId);

    /// <summary>Checks an asynchronous commit, allowing the gate to read through its ObjectSpace asynchronously.</summary>
    ValueTask<SpoGateResult> CheckAsync(SpoChangeEntry change, ISpoExecutionContext context, ISpoObjectSpace space, Guid? companyId,
        Guid? originalCompanyId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Check(change, context, space, companyId, originalCompanyId));
}
