using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Core.Remote;

namespace Frelis.SPO.Core.Model;

/// <summary>The fingerprint a middle-tier client and server compare before any work: SHA-256 over the canonical model (D-164).</summary>
/// <remarks>
/// <para>Covers what the wire depends on: entity ids, field numbers, slot types and nullability, the members of complex value types (their packed
/// numbers, slot types and nullability), the key, associations (names, kinds, targets, foreign-key field numbers), the hierarchy, the wire-relevant
/// options (soft delete and versioning as each entity has them in effect, company ownership, sequential numbers and their series fields, type names),
/// and the model's tenant and company mode (card P1.F26.21). Not covered: CLR, table and column names, indexes, filters and hooks, which never travel.</para>
/// <para>Canonical: entities by id, fields by number, associations by name, invariant culture, no hash codes, so every process, machine and
/// runtime computes the same text. Exact match is required (owner, 2026-11-21); additive compatibility is not in step F26.</para>
/// </remarks>
internal static class SpoModelFingerprint
{
    private const string FormatTag = "spo-model-fingerprint/2";
    private const int KeyFieldNumber = Schema.BaseFieldNumbers.Id;

    private static readonly ConditionalWeakTable<SpoModel, string> Cache = [];
    private static readonly ConditionalWeakTable<SpoModelDefinition, string> DefinitionCache = [];

    /// <summary>The model-wide settings the fingerprint covers: the defaults of the base classes' switches and the context modes.</summary>
    /// <param name="SoftDelete">The model's soft-delete switch (D-77); an entity's own <c>[SpoSoftDelete]</c> wins over it.</param>
    /// <param name="Versioning">The model's versioning switch (D-77); an entity's own <c>[SpoVersioning]</c> wins over it.</param>
    /// <param name="TenantMode">Tenant mode (D-88).</param>
    /// <param name="CompanyMode">Company mode (D-88, D-156).</param>
    /// <param name="ActorIds">Whether the model stores built-in security actor IDs (D-177).</param>
    internal readonly record struct ModelSettings(bool SoftDelete, bool Versioning, bool TenantMode, bool CompanyMode, bool ActorIds = false)
    {
        /// <summary>The settings of a builder nobody configured: both switches on, neither mode.</summary>
        public static ModelSettings Default => new(true, true, false, false);
    }

    /// <summary>The fingerprint of a model, computed once per model.</summary>
    public static string Of(SpoModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Cache.GetValue(model, static m => Compute(m.Entities,
            new ModelSettings(m.BaseObjectOptions.SoftDelete, m.BaseObjectOptions.Versioning, m.TenantMode, m.CompanyMode, m.BaseObjectOptions.ActorIds)));
    }

    /// <summary>The fingerprint of a model definition, computed once per definition; equal to that of every model built from it.</summary>
    public static string Of(SpoModelDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return DefinitionCache.GetValue(definition, static d => Compute(d.Entities,
            new ModelSettings(d.BaseObjectOptions.SoftDelete, d.BaseObjectOptions.Versioning, d.Options.TenantMode, d.Options.CompanyMode, d.BaseObjectOptions.ActorIds)));
    }

    /// <summary>The fingerprint of a set of entities under the default model settings: 64 lowercase hex characters.</summary>
    public static string Compute(IReadOnlyCollection<EntityMetadata> entities) => Compute(entities, ModelSettings.Default);

    /// <summary>The fingerprint of a set of entities under <paramref name="settings"/>: 64 lowercase hex characters.</summary>
    public static string Compute(IReadOnlyCollection<EntityMetadata> entities, ModelSettings settings) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalText(entities, settings))));

    /// <summary>The canonical text the fingerprint hashes under the default model settings.</summary>
    internal static string CanonicalText(IReadOnlyCollection<EntityMetadata> entities) => CanonicalText(entities, ModelSettings.Default);

    /// <summary>The canonical text the fingerprint hashes; one line for the model, then one per entity, field, value type member and association.</summary>
    internal static string CanonicalText(IReadOnlyCollection<EntityMetadata> entities, ModelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var text = new StringBuilder(FormatTag).Append('\n');
        text.Append("M tenant=").Append(settings.TenantMode ? '1' : '0').Append(" company=").Append(settings.CompanyMode ? '1' : '0').Append(settings.ActorIds ? " actors=1" : string.Empty).Append('\n');
        // Card P1.F5d.10: the upload tables of a server never travel, so a client with or without them is the same model.
        foreach (var entity in entities.Where(static e => e.Id != Abstractions.Files.SpoFileUpload.SpoMetadata.Id && e.Id != Abstractions.Files.SpoFileUploadPiece.SpoMetadata.Id)
            .OrderBy(static e => e.Id.Value))
        {
            text.Append("E ").Append(Id(entity.Id))
                .Append(" soft=").Append(Flag(entity.BaseObject?.SoftDelete))
                .Append(" version=").Append(Flag(entity.BaseObject?.Versioning))
                .Append(" softx=").Append(Effective(entity, Schema.BaseFieldNumbers.IsDeleted, entity.BaseObject?.SoftDelete ?? settings.SoftDelete))
                .Append(" versionx=").Append(Effective(entity, Schema.BaseFieldNumbers.Version, entity.BaseObject?.Versioning ?? settings.Versioning))
                .Append(" company=").Append(entity.CompanyOwned ? '1' : '0')
                .Append(" type=").Append(Text(entity.TypeName))
                .Append(" key=").Append(entity.Properties.Any(static p => p.Number == KeyFieldNumber) ? KeyFieldNumber : 0)
                .Append('\n');
            if (entity.Hierarchy is { } h)
                text.Append("H root=").Append(Id(h.RootId)).Append(" parent=").Append(Id(h.ParentId))
                    .Append(" mode=").Append(h.Mode.ToString()).Append(" table=").Append(Id(h.TableId))
                    .Append(" type=").Append(Text(h.TypeName)).Append('\n');
            foreach (var p in entity.Properties.OrderBy(static p => p.Number))
            {
                // Generated metadata exposes these fields even when the model has no actor ID columns.
                if (!settings.ActorIds && p.Number is Schema.BaseFieldNumbers.CreatedById or Schema.BaseFieldNumbers.ModifiedById or Schema.BaseFieldNumbers.DeletedById)
                    continue;
                text.Append("P ").Append(p.Number.ToString(CultureInfo.InvariantCulture))
                    .Append(' ').Append(Slot(p))
                    .Append(p.IsNullable ? " null" : " notnull");
                if (p.Sequential is { } s)
                    text.Append(" seq=").Append(string.Join(',', s.SeriesFieldNumbers.Select(static n => n.ToString(CultureInfo.InvariantCulture))));
                text.Append('\n');
                // A value type member travels as its own field, by the packed number of owner and member (card P1.F26.21).
                foreach (var m in p.ValueType?.Members ?? [])
                    text.Append("V ").Append(Schema.ValueMemberNumbers.Of(p.Number, m.Number).ToString(CultureInfo.InvariantCulture))
                        .Append(' ').Append(Slot(m))
                        .Append(m.IsNullable ? " null" : " notnull")
                        .Append('\n');
            }
            foreach (var a in entity.Associations.OrderBy(static a => a.Name, StringComparer.Ordinal))
                text.Append("A ").Append(Text(a.Name)).Append(' ').Append(Text(a.AssociationName))
                    .Append(' ').Append(a.Kind.ToString()).Append(' ').Append(Id(a.TargetEntityId))
                    .Append(" fk=").Append(string.Join(',', a.ForeignKeyFieldNumbers.Select(static n => n.ToString(CultureInfo.InvariantCulture))))
                    .Append(a.IsUnique ? " unique" : string.Empty).Append(a.IsAggregated ? " aggregated" : string.Empty)
                    .Append('\n');
        }
        return text.ToString();
    }

    // A switch in effect: the entity has the base field the switch keeps, and the switch is on (the entity's own wins over the model's, D-52).
    private static char Effective(EntityMetadata entity, int baseField, bool switchedOn) =>
        switchedOn && entity.Properties.Any(p => p.Number == baseField) ? '1' : '0';

    // Complex values travel as their members. Enums use their underlying form. A type without a wire form still gets
    // a stable name so the fingerprint never fails. Writing such a value is the wire error.
    private static string Slot(PropertyMetadata p)
    {
        if (p.ValueType is not null)
            return "value";
        return SpoWireType.TryKindOf(p.ClrType, p.EnumUnderlyingType, out var kind, out var enumType)
            ? (enumType is null ? kind.ToString() : "enum:" + kind.ToString())
            : "clr:" + (p.ClrType.FullName ?? p.ClrType.Name);
    }

    private static string Id(EntityId id) => id.Value.ToString("D");

    private static string Flag(bool? value) => value switch { null => "-", true => "1", false => "0" };

    // Names are length-prefixed so that no name can imitate the separators of the canonical text.
    private static string Text(string? value) =>
        value is null ? "-" : value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value;
}
