using System.Data.Common;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;

namespace Frelis.SPO.Core.Sql;

/// <summary>The modeled field a statement parameter reads or writes and its diagnostics classification.</summary>
/// <remarks>The link is attached to the canonical column by reference without changing public schema equality.</remarks>
internal sealed record ParameterField(PropertyMetadata? Property, bool IsSensitive)
{
    private static readonly ConditionalWeakTable<SchemaColumn, ParameterField> Fields = new();
    private static readonly ConditionalWeakTable<DbParameter, ParameterField> BoundFields = new();
    public static readonly ParameterField LoggableRaw = new(null, false);

    public static ParameterField? Of(SchemaColumn? column) =>
        column is not null && Fields.TryGetValue(column, out var field) ? field : null;

    public static ParameterField? OfBound(DbParameter parameter) => BoundFields.TryGetValue(parameter, out var field) ? field : null;

    public static void Bind(DbCommand command, IReadOnlyList<ParameterField?>? fields)
    {
        if (!ValueMarks.Enabled)
            return;
        var complete = fields?.Count == command.Parameters.Count;
        for (var index = 0; index < command.Parameters.Count; index++)
            Bind(command.Parameters[index], complete ? fields?[index] : null);
    }

    public static void Bind(DbParameter parameter, SchemaColumn column)
    {
        if (ValueMarks.Enabled)
            Bind(parameter, Of(column));
    }

    private static void Bind(DbParameter parameter, ParameterField? field)
    {
        if (field is null)
            BoundFields.Remove(parameter); // A pooled command can bind a different statement with the same SQL text.
        else
            BoundFields.AddOrUpdate(parameter, field);
    }

    public static SchemaColumn Link(SchemaColumn column, PropertyMetadata property, PropertyMetadata owner, EntityMetadata entity)
    {
        var sensitive = entity.SecurityRelevant || property.IsProtected || property.AuditTreatment is not null
            || owner.IsProtected || owner.AuditTreatment is not null;
        Fields.Add(column, new ParameterField(property, sensitive));
        return column;
    }

    public static SchemaColumn Copy(SchemaColumn column, SchemaColumn source, bool activating = false)
    {
        if ((activating || ValueMarks.Enabled) && Of(source) is { } field)
            Fields.Add(column, field);
        return column;
    }
}
