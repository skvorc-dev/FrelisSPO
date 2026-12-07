using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Migrations;

/// <summary>
/// Computes the canonical, provider-neutral SHA-256 definition hash of a translated view (card P1.F19.5a, D-100, D-68).
/// </summary>
/// <remarks>
/// Uses only stable entity/view IDs, field numbers, operator kinds, typed invariant literal values, and storage formats — never CLR names
/// and never rendered SQL text. Renaming a source class or property alone does not change the hash; changing a filter constant, operator,
/// selected field, aggregate, or storage format does.
/// </remarks>
internal static class ViewDefinitionHash
{
    public static string Compute(ViewMetadata view, EntityInfo root, SpoQuery rawQuery,
        IReadOnlyDictionary<string, IReadOnlyList<int>> members, IReadOnlyList<SchemaColumn> viewColumns, SpoModel model)
    {
        var sb = new StringBuilder();
        sb.Append("v1\n");
        sb.Append("root ").Append(root.Metadata.Id.Value.ToString("D", CultureInfo.InvariantCulture)).Append('\n');
        if (model.TenantMode)
            sb.Append("tenantMode 1\n");
        if (model.CompanyMode)
            sb.Append("companyMode 1\n");

        if (rawQuery.References is { Count: > 0 } references)
        {
            foreach (var r in references)
            {
                var parentEntity = r.Parent is null
                    ? root
                    : model.EntityOfTable(references.First(x => string.Equals(x.Path, r.Parent, StringComparison.Ordinal)).Table);
                var targetEntity = model.EntityOfTable(r.Table);
                sb.Append("ref ")
                    .Append(r.Parent ?? "").Append(' ')
                    .Append(FieldToken(parentEntity, r.ParentColumn)).Append("->")
                    .Append(targetEntity?.Metadata.Id.Value.ToString("D", CultureInfo.InvariantCulture) ?? r.Table.Name).Append(':')
                    .Append(FieldToken(targetEntity, r.Column)).Append('\n');
            }
        }

        if (rawQuery.Where is not null)
        {
            sb.Append("where ");
            WritePredicate(sb, root, rawQuery.References, rawQuery.Where, model);
            sb.Append('\n');
        }

        if (rawQuery.Grouping is { } grouping)
        {
            sb.Append("groupBy");
            foreach (var key in grouping.Keys)
                sb.Append(' ').Append(ColumnToken(root, rawQuery.References, key, model));
            sb.Append('\n');
            if (grouping.Having is not null)
            {
                sb.Append("having ");
                WritePredicate(sb, root, rawQuery.References, grouping.Having, model);
                sb.Append('\n');
            }
        }

        for (var i = 0; i < view.Properties.Count; i++)
        {
            var prop = view.Properties[i];
            var col = viewColumns[i];
            sb.Append("out ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(' ')
                .Append(col.StorageType).Append(col.IsNullable ? "?" : "!")
                .Append(" fmt=").Append(FormatOf(col));
            if (members.TryGetValue(prop.Name, out var sources))
            {
                foreach (var idx in sources)
                {
                    sb.Append(' ');
                    if (rawQuery.Grouping is { } grp && idx >= 0 && idx < grp.Outputs.Count)
                    {
                        var o = grp.Outputs[idx];
                        sb.Append(o.Function).Append('(')
                            .Append(o.Column is null ? "*" : ColumnToken(root, rawQuery.References, o.Column, model))
                            .Append(')');
                    }
                    else if (rawQuery.Columns is { } cols && idx >= 0 && idx < cols.Count)
                    {
                        sb.Append(ColumnToken(root, rawQuery.References, cols[idx], model));
                    }
                }
            }
            sb.Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string FormatOf(SchemaColumn col) => col.StorageType switch
    {
        SpoStorageType.Guid => col.GuidFormat.ToString(),
        SpoStorageType.DateTime => col.DateTimeFormat.ToString(),
        SpoStorageType.DateTimeOffset => col.DateTimeOffsetFormat.ToString(),
        SpoStorageType.Decimal => $"{col.DecimalFormat}({col.Precision?.ToString(CultureInfo.InvariantCulture) ?? "-"},{col.Scale?.ToString(CultureInfo.InvariantCulture) ?? "-"})",
        SpoStorageType.String when col.EnumFormat.IsText() => col.EnumFormat.ToString(),
        _ => "-",
    };

    private static string ColumnToken(EntityInfo root, IReadOnlyList<SpoReferenceJoin>? references, string columnName, SpoModel model)
    {
        var stored = root.Table.StoredTable ?? root.Table;
        if (stored.TenantColumn is { } tc && string.Equals(columnName, tc, StringComparison.Ordinal))
            return "$tenant";
        if (stored.CompanyColumn is { } cc && string.Equals(columnName, cc, StringComparison.Ordinal))
            return "$company";

        var dot = columnName.LastIndexOf('.');
        if (dot > 0 && references is not null)
        {
            var path = columnName[..dot];
            var leaf = columnName[(dot + 1)..];
            var chain = new Stack<string>();
            var currentPath = path;
            while (currentPath is not null)
            {
                var join = references.FirstOrDefault(r => string.Equals(r.Path, currentPath, StringComparison.Ordinal));
                if (join is null)
                    break;
                var parentEntity = join.Parent is null
                    ? root
                    : model.EntityOfTable(references.First(r => string.Equals(r.Path, join.Parent, StringComparison.Ordinal)).Table);
                if (string.Equals(currentPath, path, StringComparison.Ordinal))
                {
                    var targetEntity = model.EntityOfTable(join.Table);
                    chain.Push(FieldToken(targetEntity, leaf));
                }
                chain.Push(FieldToken(parentEntity, join.ParentColumn));
                currentPath = join.Parent;
            }
            return string.Join(".", chain);
        }
        return FieldToken(root, columnName);
    }

    private static string FieldToken(EntityInfo? entity, string columnName)
    {
        if (entity is null)
            return columnName;
        var entityId = entity.Metadata.Id.Value.ToString("D", CultureInfo.InvariantCulture);
        for (var i = 0; i < entity.Table.Columns.Count; i++)
        {
            if (string.Equals(entity.Table.Columns[i].Name, columnName, StringComparison.Ordinal))
                return $"{entityId}#{entity.ColumnProperties[i].Number.ToString(CultureInfo.InvariantCulture)}";
        }
        return $"{entityId}#{columnName}";
    }

    private static void WritePredicate(StringBuilder sb, EntityInfo owner, IReadOnlyList<SpoReferenceJoin>? references, SpoPredicate predicate, SpoModel model)
    {
        switch (predicate)
        {
            case SpoConstantPredicate c:
                sb.Append(c.Value ? "const(1)" : "const(0)");
                break;
            case SpoAndPredicate a:
                sb.Append("and(");
                WritePredicate(sb, owner, references, a.Left, model);
                sb.Append(',');
                WritePredicate(sb, owner, references, a.Right, model);
                sb.Append(')');
                break;
            case SpoOrPredicate o:
                sb.Append("or(");
                WritePredicate(sb, owner, references, o.Left, model);
                sb.Append(',');
                WritePredicate(sb, owner, references, o.Right, model);
                sb.Append(')');
                break;
            case SpoNotPredicate n:
                sb.Append("not(");
                WritePredicate(sb, owner, references, n.Operand, model);
                sb.Append(')');
                break;
            case SpoNullCheckPredicate n:
                sb.Append(n.IsNull ? "isNull(" : "notNull(")
                    .Append(ColumnToken(owner, references, n.Column, model)).Append(')');
                break;
            case SpoComparisonPredicate c:
                sb.Append("cmp(").Append(ColumnToken(owner, references, c.Column, model))
                    .Append(',').Append(c.Operator).Append(',').Append(Literal(c.Value)).Append(')');
                break;
            case SpoColumnComparisonPredicate c:
                sb.Append("colCmp(").Append(ColumnToken(owner, references, c.Column, model))
                    .Append(',').Append(c.Operator).Append(',').Append(ColumnToken(owner, references, c.OtherColumn, model)).Append(')');
                break;
            case SpoStringMatchPredicate s:
                sb.Append("str(").Append(s.Kind).Append(',').Append(ColumnToken(owner, references, s.Column, model))
                    .Append(',').Append(Literal(s.Text)).Append(')');
                break;
            case SpoKeyInPredicate k:
                sb.Append("in(").Append(string.Join(",", k.Columns.Select(c => ColumnToken(owner, references, c, model))))
                    .Append(";[").Append(string.Join(";", k.Keys.Select(row => string.Join(",", row.Select(Literal))))).Append("])");
                break;
            case SpoCollectionPredicate col:
                var child = model.EntityOfTable(col.Child);
                sb.Append("coll(").Append(col.Kind).Append(',')
                    .Append(child?.Metadata.Id.Value.ToString("D", CultureInfo.InvariantCulture) ?? col.Child.Name).Append(',');
                if (col.Condition is not null && child is not null)
                    WritePredicate(sb, child, null, col.Condition, model);
                sb.Append(')');
                break;
            default:
                sb.Append(predicate.GetType().Name);
                break;
        }
    }

    private static string Literal(object? value) => value switch
    {
        null => "null",
        bool b => b ? "bool:1" : "bool:0",
        string s => $"str:{s.Length}:{s}",
        Guid g => "guid:" + g.ToString("D", CultureInfo.InvariantCulture),
        DateTime dt => "dt:" + dt.ToString("O", CultureInfo.InvariantCulture) + ":" + dt.Kind,
        DateTimeOffset dto => "dto:" + dto.ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => "date:" + d.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly t => "time:" + t.ToString("O", CultureInfo.InvariantCulture),
        decimal m => "dec:" + m.ToString(CultureInfo.InvariantCulture),
        double d => "dbl:" + d.ToString("R", CultureInfo.InvariantCulture),
        float f => "flt:" + f.ToString("R", CultureInfo.InvariantCulture),
        byte[] bytes => "bin:" + Convert.ToHexStringLower(bytes),
        IFormattable fmt => value.GetType().Name + ":" + fmt.ToString(null, CultureInfo.InvariantCulture),
        _ => value.GetType().Name + ":" + value,
    };
}
