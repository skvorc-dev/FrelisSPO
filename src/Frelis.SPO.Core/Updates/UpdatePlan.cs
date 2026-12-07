using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Schema;

namespace Frelis.SPO.Core.Updates;

/// <summary>The update scripts and seeders of one module (D-187), checked and in run order.</summary>
internal sealed class ModuleUpdates(string module, IReadOnlyList<ISpoUpdateScript> scripts, IReadOnlyList<ISpoSeeder> seeders)
{
    public string Module { get; } = module;

    /// <summary>The scripts, by phase and then by <see cref="ISpoUpdateScript.Order"/>.</summary>
    public IReadOnlyList<ISpoUpdateScript> Scripts { get; } = scripts;

    public IReadOnlyList<ISpoSeeder> Seeders { get; } = seeders;

    public IEnumerable<ISpoUpdateScript> Of(SpoUpdatePhase phase) => Scripts.Where(s => s.Phase == phase);
}

/// <summary>What the registered modules declare for the update (D-187): checked once when the definition is made, in module registration order.</summary>
/// <remarks>
/// Registration order is the dependency order: a module that depends on another registers after it. The rules that make a record
/// reliable are checked here, before anything is opened: an id is a non-empty text of at most 100 characters, unique in its module,
/// and two scripts of one module and phase never share an order, so the order is a plain sequence.
/// </remarks>
internal sealed class UpdatePlan
{
    public static readonly UpdatePlan Empty = new([]);

    private UpdatePlan(IReadOnlyList<ModuleUpdates> modules) => Modules = modules;

    public IReadOnlyList<ModuleUpdates> Modules { get; }

    public bool IsEmpty => Modules.Count == 0;

    public static UpdatePlan Build(IEnumerable<ISpoModule> modules)
    {
        var found = new List<ModuleUpdates>();
        foreach (var group in modules.GroupBy(static m => m.Stream, StringComparer.Ordinal))
        {
            var scripts = new List<ISpoUpdateScript>();
            var seeders = new List<ISpoSeeder>();
            foreach (var module in group)
            {
                scripts.AddRange(module.UpdateScripts ?? []);
                seeders.AddRange(module.Seeders ?? []);
            }
            if (scripts.Count == 0 && seeders.Count == 0)
                continue;
            if (group.Key.Length is 0 or > UpdateScriptTable.ModuleLength)
                throw new SpoUpdateException(SpoUpdateErrorKind.InvalidScript, group.Key);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var orders = new HashSet<(SpoUpdatePhase, int)>();
            foreach (var script in scripts)
            {
                var id = script?.Id;
                if (script is null || string.IsNullOrWhiteSpace(id) || id.Length > UpdateScriptTable.ScriptIdLength || !Enum.IsDefined(script.Phase)
                    || !ids.Add(id) || !orders.Add((script.Phase, script.Order)))
                    throw new SpoUpdateException(SpoUpdateErrorKind.InvalidScript, group.Key, id);
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var seeder in seeders)
            {
                if (seeder is null || string.IsNullOrWhiteSpace(seeder.Name) || seeder.Version < 1 || !names.Add(seeder.Name))
                    throw new SpoUpdateException(SpoUpdateErrorKind.InvalidScript, group.Key, seeder?.Name);
                var stampId = UpdateScriptTable.SeederStampId(seeder.Name, seeder.Version);
                if (stampId.Length > UpdateScriptTable.ScriptIdLength || !ids.Add(stampId))
                    throw new SpoUpdateException(SpoUpdateErrorKind.InvalidScript, group.Key, seeder.Name);
            }
            found.Add(new ModuleUpdates(group.Key, [.. scripts.OrderBy(static s => s.Phase).ThenBy(static s => s.Order)], seeders));
        }
        return found.Count == 0 ? Empty : new UpdatePlan(found);
    }
}
