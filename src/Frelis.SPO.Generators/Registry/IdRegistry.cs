using System.Collections.Immutable;
using Frelis.SPO.Generators;

namespace Frelis.SPO.Generators.Registry;

/// <summary>The id registry (D-97, card P1.F2c-2.1a): every entity id and field number the solution ever used, retired ones kept.</summary>
/// <remarks>
/// Equatable by value, so the registry text becomes a cached step of the incremental pipeline and an unchanged file re-runs nothing.
/// The records are in the file's order after a read; the writer always writes them in the canonical sorted order.
/// </remarks>
internal sealed record IdRegistry(EquatableArray<IdRecord> Records)
{
    /// <summary>The registry of an empty file: no records, nothing to check.</summary>
    public static readonly IdRegistry Empty = new(new EquatableArray<IdRecord>(ImmutableArray<IdRecord>.Empty));
}

/// <summary>What the build does with the registry: the MSBuild property <c>SpoIdRegistry</c>, visible to the compiler.</summary>
internal enum IdRegistryMode
{
    /// <summary>The file is not read: no file, or Off.</summary>
    Off,

    /// <summary>The registry is read and what it finds is reported as warnings.</summary>
    Warn,

    /// <summary>The registry is read and what it finds is reported as errors.</summary>
    Enforce,
}

/// <summary>Resolves the mode from the <c>SpoIdRegistry</c> property.</summary>
internal static class IdRegistryModes
{
    /// <summary>
    /// The mode the property names. A missing or unknown value is Warn when a registry file exists and Off when it does not:
    /// a silently ignored registry is a trap, and without a file there is nothing to read.
    /// </summary>
    public static IdRegistryMode Of(string? property, bool fileExists)
    {
        if (string.Equals(property, "Off", StringComparison.OrdinalIgnoreCase))
            return IdRegistryMode.Off;
        if (string.Equals(property, "Warn", StringComparison.OrdinalIgnoreCase))
            return IdRegistryMode.Warn;
        if (string.Equals(property, "Enforce", StringComparison.OrdinalIgnoreCase))
            return IdRegistryMode.Enforce;
        return fileExists ? IdRegistryMode.Warn : IdRegistryMode.Off;
    }
}
