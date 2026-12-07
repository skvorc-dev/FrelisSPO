namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>
/// A write gate (<see cref="ISpoWriteGate"/>) that can also answer for a set of rows (D-137, card P1.F22.2; experimental, D-64).
/// </summary>
/// <remarks>
/// A bulk call changes rows without loading them, so a gate that looks at objects cannot see it. With a registered write gate that does not
/// implement this interface, <c>ExecuteUpdate</c> and <c>ExecuteDelete</c> are refused (<c>SPO1177</c>) unless the ObjectSpace is a system
/// ObjectSpace. Every registered gate is asked; the first denial wins, and the extra filters of all answers are ANDed to the statement.
/// </remarks>
public interface ISpoBulkWriteGate
{
    /// <summary>Decides whether the call may run, from the class, the operation and the set fields.</summary>
    /// <param name="change">What the call does.</param>
    /// <param name="context">The ObjectSpace's execution context.</param>
    /// <returns>Allow, allow with an extra filter, or deny.</returns>
    SpoBulkGateResult CheckBulk(SpoBulkChange change, ISpoExecutionContext context);
}
