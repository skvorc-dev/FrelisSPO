using Frelis.SPO.Abstractions.Entities;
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

    internal string Entity(string fullName)
    {
        var existing = records.OfType<EntityIdRecord>().SingleOrDefault(record => record.Status == IdRecordStatus.Active
            && record.Class == fullName && record.Assembly == assembly);
        if (existing is not null)
        {
            if (!Guid.TryParseExact(existing.Id, "D", out _))
                throw new ArgumentException($"The identifier registry has no entity GUID for {fullName}.");
            return existing.Id;
        }

        var id = SpoGuid.NewVersion7().ToString("D");
        records.Add(new EntityIdRecord(id, fullName, assembly, IdRecordStatus.Active, null));
        return id;
    }

    internal IReadOnlyDictionary<string, int> Fields(string fullName, IEnumerable<string> properties)
    {
        var fields = records.OfType<FieldIdRecord>().Where(record => record.Root == fullName
            && (record.RootAssembly is null || record.RootAssembly == assembly)).ToArray();
        var reserved = fields.Select(static field => field.Number).ToHashSet();
        var active = fields.Where(field => field.Status == IdRecordStatus.Active && field.Owner == fullName)
            .ToDictionary(static field => field.Name, StringComparer.Ordinal);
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
