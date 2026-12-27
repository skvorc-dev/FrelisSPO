using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Generators.Registry;

namespace Frelis.SPO.Tooling;

internal sealed class ScaffoldRegistry
{
    private readonly string assembly;
    private readonly List<IdRecord> records;

    internal ScaffoldRegistry(string? text, string assembly)
    {
        this.assembly = assembly;
        if (text is null)
        {
            records = [];
            return;
        }

        var read = IdRegistryReader.Read(text);
        if (read.Registry is not { } parsed)
            throw new ArgumentException($"The identifier registry is invalid at offset {read.Offset} ({read.Reason}).", nameof(text));
        records = [.. parsed.Records.Items];
    }

    private IEnumerable<EntityIdRecord> MappedEntities => records.OfType<EntityIdRecord>()
        .Where(record => record.Assembly == assembly && record.TableName is not null);

    internal bool HasLegacyEntity(string fullName, StringComparison comparison) => records.OfType<EntityIdRecord>().Any(record => record.Status == IdRecordStatus.Active
        && string.Equals(record.Class, fullName, comparison) && record.Assembly == assembly && record.TableName is null);

    // Reserve physical bindings even for tables outside this catalog selection. A newly seen table must not take their class or field numbers.
    internal void ReserveMappedNames(string @namespace, HashSet<string> names)
    {
        var mapped = MappedEntities.Select(record => (Record: record, Name: LocalName(record.Class, @namespace)))
            .Where(item => item.Name is not null).GroupBy(item => item.Name!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in mapped)
        {
            if (group.Count(item => item.Record.Status == IdRecordStatus.Active) > 1 || !NamingRules.IsCSharpName(group.Key) || !names.Add(group.Key))
                throw new InvalidOperationException($"The identifier registry has a conflicting scaffolded class name {group.Key}.");
        }
    }

    internal string? MappedName(SpoCatalogTable table, string @namespace)
    {
        var matches = MappedEntities.Where(record => record.Status == IdRecordStatus.Active
            && record.TableSchema == table.Schema && record.TableName == table.Name).Take(2).ToArray();
        if (matches.Length == 0)
            return null;
        if (matches.Length > 1)
            throw new InvalidOperationException($"The identifier registry has more than one active binding for table {table.Schema}.{table.Name}.");
        if (LocalName(matches[0].Class, @namespace) is not { } name || !NamingRules.IsCSharpName(name))
            throw new InvalidOperationException($"The registered class {matches[0].Class} cannot be generated in namespace {@namespace}.");
        return name;
    }

    private static string? LocalName(string fullName, string @namespace)
    {
        var prefix = @namespace + ".";
        if (!fullName.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var name = fullName[prefix.Length..];
        return name.Contains('.') ? null : name;
    }

    internal string Entity(string fullName, SpoCatalogTable table)
    {
        var existing = records.OfType<EntityIdRecord>().SingleOrDefault(record => record.Status == IdRecordStatus.Active
            && record.Class == fullName && record.Assembly == assembly);
        if (existing is not null)
        {
            if (!Guid.TryParseExact(existing.Id, "D", out _))
                throw new ArgumentException($"The identifier registry has no entity GUID for {fullName}.");
            if (existing.TableName is null)
                records[records.IndexOf(existing)] = existing with { TableSchema = table.Schema, TableName = table.Name };
            else if (existing.TableSchema != table.Schema || existing.TableName != table.Name)
                throw new InvalidOperationException($"The registered class {fullName} already belongs to table {existing.TableSchema}.{existing.TableName}.");
            return existing.Id;
        }

        var id = SpoGuid.NewVersion7().ToString("D");
        records.Add(new EntityIdRecord(id, fullName, assembly, IdRecordStatus.Active, null, table.Schema, table.Name));
        return id;
    }

    internal IReadOnlyDictionary<string, int> Fields(string fullName, IEnumerable<string> properties)
    {
        var fields = records.OfType<FieldIdRecord>().Where(record => record.Root == fullName
            && (record.RootAssembly is null || record.RootAssembly == assembly)).ToArray();
        var reserved = fields.Select(static field => field.Number).ToHashSet();
        var active = new Dictionary<string, FieldIdRecord>(StringComparer.Ordinal);
        foreach (var field in fields.Where(field => field.Status == IdRecordStatus.Active && field.Owner == fullName))
        {
            if (!active.TryAdd(field.Name, field))
                throw new SpoModelException(SpoModelException.ScaffoldRefused,
                    $"The identifier registry has more than one active field named '{field.Name}' for '{fullName}'. Keep only the verified active record.");
        }
        var allocated = new Dictionary<string, int>(StringComparer.Ordinal);
        var next = 1;
        foreach (var name in properties)
        {
            if (active.TryGetValue(name, out var existing))
            {
                allocated.Add(name, existing.Number);
                if (existing.RootAssembly is null)
                    records[records.IndexOf(existing)] = existing with { RootAssembly = assembly };
                continue;
            }

            while (!reserved.Add(next))
                next = checked(next + 1);
            allocated.Add(name, next);
            records.Add(new FieldIdRecord(fullName, fullName, next, name, IdRecordStatus.Active, null, assembly));
        }
        return allocated;
    }

    internal string ToJson() => IdRegistryWriter.Write(records);
}
