namespace Frelis.SPO.Generators.Registry;

internal static class FieldNumberPolicy
{
    internal const int ReservedStart = 1_000_000;
    internal const int ExtensionStart = 1_000;

    internal static bool IsFrameworkAssembly(string assemblyName) =>
        assemblyName.StartsWith("Frelis.SPO.", StringComparison.Ordinal)
        && !assemblyName.StartsWith("Frelis.SPO.Tests", StringComparison.Ordinal);
}
