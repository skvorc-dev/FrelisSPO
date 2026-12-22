using Frelis.SPO.Abstractions.Providers;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Declares the guarantees a fixture's provider can enforce without opening a test database during discovery.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ConformanceProviderCapabilitiesAttribute(params SpoCapability[] capabilities) : Attribute
{
    /// <summary>The capabilities exercised by the fixture.</summary>
    public IReadOnlyList<SpoCapability> Capabilities { get; } = Array.AsReadOnly(capabilities);
}
