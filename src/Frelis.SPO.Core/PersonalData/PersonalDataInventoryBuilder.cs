using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Core.PersonalData;

/// <summary>Builds the personal-data inventory of a model from its metadata (D-94, card P1.F17.1).</summary>
internal static class PersonalDataInventoryBuilder
{
    private const string CreatedAt = "CreatedAt";

    /// <summary>Lists every protected field of every concrete class, fields in field-number order.</summary>
    /// <param name="entities">The persistent entities of the model, in model order.</param>
    /// <param name="subjectRequired">The model's <c>SubjectRequired</c> setting.</param>
    /// <exception cref="SpoModelException">A personal-data field has no single path to its data subject (SPO1312).</exception>
    public static SpoPersonalDataInventory Build(IReadOnlyList<EntityMetadata> entities, bool subjectRequired)
    {
        var paths = SubjectPathResolver.Resolve(entities);
        var byId = entities.ToDictionary(static e => e.Id);
        var parents = entities.Where(static e => e.Hierarchy is not null).Select(static e => e.Hierarchy!.ParentId).ToHashSet();
        var fields = new List<SpoPersonalDataField>();
        foreach (var entity in entities)
        {
            // An abstract class of a hierarchy has no rows of its own; its fields are listed with each class below it.
            if (entity.CreateInstance is null && parents.Contains(entity.Id))
                continue;
            foreach (var property in entity.Properties.OrderBy(static p => p.Number))
            {
                if (property.Protection is not { } protection)
                    continue;
                var personal = protection.IsPersonalData;
                var from = protection.RetentionFrom ?? (protection.Purpose is not null || protection.Retention is not null ? CreatedAt : null);
                var path = personal && paths.TryGetValue((entity.Id, property.Number), out var numbers) ? Names(entity, numbers, byId) : [];
                fields.Add(new SpoPersonalDataField(entity.ClrName, entity.Id, property.ClrName, property.Number,
                    personal ? SpoPersonalDataKind.Personal : SpoPersonalDataKind.Confidential, protection.Purpose, protection.LegalBasis,
                    protection.Retention, from, protection.Retain, protection.Searchable, path, personal && subjectRequired,
                    protection.ExportExclude));
            }
        }
        return new SpoPersonalDataInventory(fields);
    }

    // The names of the references along a path: the reference of the entity, then of its target, and so on.
    private static List<string> Names(EntityMetadata entity, IReadOnlyList<int> numbers, Dictionary<EntityId, EntityMetadata> byId)
    {
        var names = new List<string>(numbers.Count);
        var at = entity;
        foreach (var number in numbers)
        {
            names.Add(at.Properties.First(p => p.Number == number).ClrName);
            var end = at.Associations.First(a => a.ForeignKeyFieldNumbers.Count == 1 && a.ForeignKeyFieldNumbers[0] == number);
            if (!byId.TryGetValue(end.TargetEntityId, out var next))
                break;
            at = next;
        }
        return names;
    }
}
