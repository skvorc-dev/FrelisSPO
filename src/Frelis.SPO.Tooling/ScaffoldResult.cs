using System.Collections.ObjectModel;

namespace Frelis.SPO.Tooling;

/// <summary>The generated entity and module source, identifier registry and mapping report.</summary>
public sealed class ScaffoldResult
{
    internal ScaffoldResult(IDictionary<string, string> files, string registryJson, ScaffoldReport report)
    {
        Files = new ReadOnlyDictionary<string, string>(files);
        RegistryJson = registryJson;
        Report = report;
    }

    /// <summary>The C# source files keyed by their file names.</summary>
    public IReadOnlyDictionary<string, string> Files { get; }

    /// <summary>The contents of the generated spo-ids.json file.</summary>
    public string RegistryJson { get; }

    /// <summary>Reports the catalog items that need attention.</summary>
    public ScaffoldReport Report { get; }
}
