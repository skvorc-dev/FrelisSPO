using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Core.ObjectSpace;

/// <summary>
/// A bulk write gate that also gets the ObjectSpace: the internal twin of <see cref="ISpoBulkWriteGate"/>, as <see cref="ISpoSpaceWriteGate"/> is for
/// <see cref="ISpoWriteGate"/>, so the security package can decide a set from what the ObjectSpace knows of its context's permissions.
/// </summary>
/// <remarks>The ObjectSpace asks this member instead of the public one when the gate implements it.</remarks>
internal interface ISpoSpaceBulkWriteGate : ISpoBulkWriteGate
{
    /// <summary>Decides whether the call may run, from the class, the operation, the set fields and the ObjectSpace.</summary>
    /// <param name="change">What the call does.</param>
    /// <param name="context">The ObjectSpace's execution context.</param>
    /// <param name="space">The ObjectSpace running the call.</param>
    /// <returns>Allow, allow with an extra filter, or deny.</returns>
    SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context, ISpoObjectSpace space);
}
