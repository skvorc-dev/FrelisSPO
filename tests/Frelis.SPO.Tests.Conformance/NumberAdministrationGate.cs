using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>A write gate that allows every change and the administrative number calls (card P1.F10.11), for tests that start, import or check numbers.</summary>
internal sealed class NumberAdministrationGate : ISpoWriteGate
{
    public static NumberAdministrationGate Instance { get; } = new();

    public SpoGateResult Check(SpoChangeEntry change, ISpoExecutionContext context) => SpoGateResult.Allow;

    public SpoGateResult CheckAdministration(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
        operation == SpoOperation.AdministerNumbers ? SpoGateResult.Allow : default;
}
