using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>The model-wide checks of the retention descriptions of protected fields (D-94, card P1.F17.1): activation is their authority.</summary>
/// <remarks>
/// The generator checks what one compilation sees; a model also holds classes of other assemblies and hand-written metadata. The grammar of a purpose and of a
/// retention is checked by <see cref="ProtectionMetadata"/> itself. Keep these rules alike to the generator's (<c>SpoMetadataGenerator.Retention</c>).
/// </remarks>
internal static class RetentionDescriptionRules
{
    private const string CreatedAt = "CreatedAt";

    /// <summary>Refuses a model whose descriptions contradict each other.</summary>
    /// <exception cref="SpoModelException">One purpose has two retentions or legal bases (SPO1470), two purposes differ only by case (SPO1471), a retention source is not a stored date field of its class (SPO1472), or a field with a retention has no creation time and names no source (SPO1473).</exception>
    public static void Validate(IReadOnlyList<EntityMetadata> entities)
    {
        var purposes = new Dictionary<string, (string Where, SpoRetentionPeriod? Retention, SpoLegalBasis Basis)>(StringComparer.Ordinal);
        var folded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in entities)
            foreach (var property in entity.Properties)
            {
                if (property.Protection is not { } protection)
                    continue;
                CheckSource(entity, property, protection);
                if (protection.Purpose is not { } purpose)
                    continue;
                var where = entity.ClrName + "." + property.ClrName;
                if (folded.TryGetValue(purpose, out var other) && !string.Equals(other, purpose, StringComparison.Ordinal))
                    throw new SpoModelException(SpoModelException.PurposeCaseClash, CoreMessages.ModelPurposeCaseClash(purpose, other));
                folded[purpose] = purpose;
                if (!purposes.TryGetValue(purpose, out var first))
                    purposes[purpose] = (where, protection.Retention, protection.LegalBasis);
                else if (!Equals(first.Retention, protection.Retention) || first.Basis != protection.LegalBasis)
                    throw new SpoModelException(SpoModelException.PurposeConflict, CoreMessages.ModelPurposeConflict(purpose, first.Where, where));
            }
    }

    private static void CheckSource(EntityMetadata entity, PropertyMetadata property, ProtectionMetadata protection)
    {
        if (protection.RetentionFrom is { } name)
        {
            var source = entity.Properties.FirstOrDefault(p => string.Equals(p.ClrName, name, StringComparison.Ordinal));
            if (source is null || (protection.RetentionFromField is { } number && source.Number != number) || !IsStoredDate(source) || source.Protection is not null)
                throw new SpoModelException(SpoModelException.RetentionSourceInvalid, CoreMessages.ModelRetentionSourceInvalid(entity.ClrName, property.ClrName, name));
            return;
        }
        if ((protection.Purpose is not null || protection.Retention is not null) && !entity.Properties.Any(static p => p.ClrName == CreatedAt && p.ClrType == typeof(DateTime)))
            throw new SpoModelException(SpoModelException.RetentionNeedsSource, CoreMessages.ModelRetentionNeedsSource(entity.ClrName, property.ClrName));
    }

    // A stored date: not a reference, not a member of a value type, not computed (a persistent property is stored), and one of the three date types.
    private static bool IsStoredDate(PropertyMetadata property) =>
        property.ReferencedType is null && property.ValueType is null && property.ClrType.IsEnum == false
        && (property.ClrType == typeof(DateOnly) || property.ClrType == typeof(DateTime) || property.ClrType == typeof(DateTimeOffset));
}
