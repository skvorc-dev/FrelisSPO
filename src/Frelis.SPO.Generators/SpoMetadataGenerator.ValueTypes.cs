using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Frelis.SPO.Generators.Registry;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Frelis.SPO.Generators;

// Complex value types (D-118 (7), D-131, card P1.F2b.11): an immutable [SpoValueType] type held by an entity property becomes one column per
// member of the owner's table. This card declares them and describes them in the metadata; the row code comes with card P1.F2b.12.
public sealed partial class SpoMetadataGenerator
{
    private const string ValueTypeAttribute = "Frelis.SPO.Abstractions.Metadata.SpoValueTypeAttribute";
    private const int MaxValueMemberNumber = 999;

    // The value type a property holds, or null when its type is no [SpoValueType] type (a Nullable<T> or an annotated class is looked through).
    internal static INamedTypeSymbol? ValueTypeSymbolOf(ITypeSymbol type)
    {
        var inner = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
        return inner is INamedTypeSymbol named && named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == ValueTypeAttribute) ? named : null;
    }

    private static bool IsNullableProperty(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T }
        || (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated);

    // Reports every error it finds and returns null when there is one, so one mistake gives its own errors and nothing is generated for the class.
    private static ValueTypeModel? AnalyzeValueType(INamedTypeSymbol type, IPropertySymbol owner, bool nullableOwner, LocationInfo ownerLocation,
        List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        var typeName = type.ToDisplayString();
        var failed = false;

        // An immutable shape: a readonly record struct or a sealed record class, without type parameters.
        var shaped = type is { IsRecord: true, IsGenericType: false }
            && ((type.TypeKind == TypeKind.Struct && type.IsReadOnly) || (type.TypeKind == TypeKind.Class && type.IsSealed));
        if (!shaped)
        {
            diagnostics.Add(new(Diagnostics.InvalidValueType, ownerLocation, Args(typeName, typeName, owner.Name, "Shape")));
            return null;
        }

        var members = new List<ValueMemberModel>();
        var used = new HashSet<int>();
        HashSet<int>? declared = null;
        foreach (var member in type.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (member.IsStatic || member.IsIndexer)
                continue;
            var field = member.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == FieldAttribute);
            if (field is null)
                continue;
            var inSource = member.Locations.Length > 0 && member.Locations[0].IsInSource;
            var location = inSource ? LocationInfo.From(member.Locations[0]) : ownerLocation;
            var number = field.ConstructorArguments.Length > 0 && field.ConstructorArguments[0].Value is int n ? n : 0;

            if (number is < 1 or > MaxValueMemberNumber || !used.Add(number))
            {
                int? next = null;
                if (inSource)
                {
                    declared ??= new HashSet<int>(type.GetMembers().OfType<IPropertySymbol>().Where(static item => !item.IsStatic && !item.IsIndexer)
                        .SelectMany(static item => item.GetAttributes()).Where(static item => item.AttributeClass?.ToDisplayString() == FieldAttribute)
                        .Select(static item => item.ConstructorArguments.FirstOrDefault().Value).OfType<int>());
                    next = FieldNumberScope.Next(1, declared, MaxValueMemberNumber + 1);
                }
                // For metadata the diagnostic points at the owning field, whose number is a separate stored identity.
                diagnostics.Add(new(Diagnostics.InvalidValueType, location, Args(typeName, member.Name, owner.Name, "Number",
                    next?.ToString(CultureInfo.InvariantCulture) ?? "")));
                failed = true;
                continue;
            }
            // Immutable: a getter and an init accessor (a mutable member could change a value that is already tracked; init lets generated code create the value).
            if (member.GetMethod is null || member.SetMethod is not { IsInitOnly: true })
            {
                diagnostics.Add(new(Diagnostics.InvalidValueType, location, Args(typeName, member.Name, owner.Name, "Mutable")));
                failed = true;
                continue;
            }

            // Card P1.F5b.9: a complex value type is versioned as a whole property; its member cannot opt out.
            if (IsNotVersioned(member))
            {
                diagnostics.Add(new(Diagnostics.NotVersionedNotAStoredField, location, Args(typeName, member.Name)));
                failed = true;
                continue;
            }

            var reason = MemberReason(member);
            var typeExpression = string.Empty;
            var memberNullable = false;
            string? enumUnderlying = null, enumMembers = null;
            if (reason is null && !TryMapType(member.Type, out typeExpression, out memberNullable, out enumUnderlying, out enumMembers))
                reason = "Type";
            if (reason is null && enumUnderlying == "ulong")
                reason = "Type";
            if (reason is not null)
            {
                diagnostics.Add(new(Diagnostics.UnsupportedValueMember, location, Args(typeName, member.Name, owner.Name, reason)));
                failed = true;
                continue;
            }

            // The sizes: the same rules as on an entity field (D-67, D-130).
            int? precision = null, scale = null, maxLength = null;
            if (member.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == PrecisionAttribute) is { } precisionAttribute)
            {
                var p = precisionAttribute.ConstructorArguments.Length > 1 && precisionAttribute.ConstructorArguments[0].Value is int pv ? pv : 0;
                var sc = precisionAttribute.ConstructorArguments.Length > 1 && precisionAttribute.ConstructorArguments[1].Value is int sv ? sv : -1;
                if (typeExpression != "decimal")
                {
                    diagnostics.Add(new(Diagnostics.PrecisionNotDecimal, location, Args(member.Name, member.Type.ToDisplayString())));
                    failed = true;
                }
                else if (p is < 1 or > 29 || sc < 0 || sc > p || sc > 28)
                {
                    diagnostics.Add(new(Diagnostics.PrecisionOutOfRange, location, Args(member.Name, p.ToString(CultureInfo.InvariantCulture), sc.ToString(CultureInfo.InvariantCulture))));
                    failed = true;
                }
                else
                    (precision, scale) = (p, sc);
            }
            if (member.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == MaxLengthAttribute) is { } lengthAttribute)
            {
                var length = lengthAttribute.ConstructorArguments.Length > 0 && lengthAttribute.ConstructorArguments[0].Value is int lv ? lv : 0;
                if (typeExpression != "string" || enumUnderlying is not null)
                {
                    diagnostics.Add(new(Diagnostics.MaxLengthNotString, location, Args(member.Name, member.Type.ToDisplayString())));
                    failed = true;
                }
                else if (length is < 1 or > MaxLengthMaximum)
                {
                    diagnostics.Add(new(Diagnostics.MaxLengthOutOfRange, location, Args(member.Name, length.ToString(CultureInfo.InvariantCulture))));
                    failed = true;
                }
                else
                    maxLength = length;
            }
            members.Add(new ValueMemberModel(number, member.Name, typeExpression, memberNullable, enumUnderlying, enumMembers, ColumnNameOf(member), precision, scale, maxLength));
        }

        if (!failed && members.Count == 0)
        {
            diagnostics.Add(new(Diagnostics.InvalidValueType, ownerLocation, Args(typeName, typeName, owner.Name, "NoMembers")));
            failed = true;
        }
        // A nullable property reads as null when every member column is NULL, so a value must have a member that is never NULL to tell the two apart.
        if (!failed && nullableOwner && members.All(static m => m.IsNullable))
        {
            diagnostics.Add(new(Diagnostics.NullableValueTypeWithoutRequiredMember, ownerLocation, Args(owner.Name, typeName)));
            failed = true;
        }
        return failed ? null : new ValueTypeModel(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), type.TypeKind == TypeKind.Struct, new(members.OrderBy(static m => m.Number).ToImmutableArray()));
    }

    // Why a member cannot be stored, by its attributes and shape; null when its type is still to be checked.
    private static string? MemberReason(IPropertySymbol member)
    {
        var attributes = member.GetAttributes().Select(static a => a.AttributeClass?.ToDisplayString()).ToList();
        if (attributes.Contains(AssociationAttribute))
            return "Reference";
        if (attributes.Contains(KeyOfAttribute))
            return "Key";
        if (attributes.Contains(SequentialAttribute))
            return "Sequential";
        var inner = member.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : member.Type;
        if (ValueTypeSymbolOf(inner) is not null)
            return "Nested";
        if (inner is INamedTypeSymbol named && IsEntityClass(named))
            return "Reference";
        if (inner is IArrayTypeSymbol { ElementType.SpecialType: not SpecialType.System_Byte } || inner is IArrayTypeSymbol { Rank: > 1 }
            || (inner.SpecialType != SpecialType.System_String && inner is not IArrayTypeSymbol
                && inner.AllInterfaces.Any(static i => i.SpecialType == SpecialType.System_Collections_IEnumerable)))
            return "Collection";
        return null;
    }

    // The ValueTypeMetadata the generated PropertyMetadata carries; the members have no delegates until card P1.F2b.12.
    private static string ValueTypeExpression(ValueTypeModel valueType)
    {
        var sb = new StringBuilder();
        sb.Append("new ").Append(MetadataNamespace).Append(".ValueTypeMetadata(typeof(").Append(valueType.TypeExpression).Append("), new ").Append(MetadataNamespace).Append(".PropertyMetadata[] { ");
        foreach (var m in valueType.Members.Items)
        {
            sb.Append("new ").Append(MetadataNamespace).Append(".PropertyMetadata(").Append(m.Number.ToString(CultureInfo.InvariantCulture)).Append(", ")
              .Append(SymbolDisplay.FormatLiteral(m.Name, quote: true)).Append(", typeof(").Append(m.ClrTypeExpression).Append("), ").Append(m.IsNullable ? "true" : "false");
            if (m.EnumUnderlyingTypeExpression is not null)
                sb.Append(", enumUnderlyingType: typeof(").Append(m.EnumUnderlyingTypeExpression).Append(')');
            if (m.EnumMembersExpression is not null)
                sb.Append(", enumMembers: ").Append(m.EnumMembersExpression);
            if (m.ColumnName is not null)
                sb.Append(", columnName: ").Append(SymbolDisplay.FormatLiteral(m.ColumnName, quote: true));
            sb.Append(')');
            var inits = new List<string>();
            if (m.Precision is not null)
                inits.Add("Precision = " + m.Precision.Value.ToString(CultureInfo.InvariantCulture) + ", Scale = " + m.Scale!.Value.ToString(CultureInfo.InvariantCulture));
            if (m.MaxLength is not null)
                inits.Add("MaxLength = " + m.MaxLength.Value.ToString(CultureInfo.InvariantCulture));
            if (inits.Count > 0)
                sb.Append(" { ").Append(string.Join(", ", inits)).Append(" }");
            sb.Append(", ");
        }
        sb.Append("}) { Create = static m => new ").Append(valueType.TypeExpression).Append(" { ");
        var i = 0;
        foreach (var m in valueType.Members.Items)
            sb.Append(m.Name).Append(" = (").Append(m.ClrTypeExpression).Append(m.IsNullable ? "?" : string.Empty).Append(")m[").Append(i++).Append(']').Append(m.IsNullable ? string.Empty : "!").Append(", ");
        sb.Append("}, Split = static v => new object?[] { ");
        foreach (var m in valueType.Members.Items)
            sb.Append("((").Append(valueType.TypeExpression).Append(")v).").Append(m.Name).Append(", ");
        return sb.Append("} }").ToString();
    }

    // How generated code reads a member of the value held in <source>: a struct that is not nullable has the member; a nullable struct or a
    // class (which may be null whatever its annotation says) yields null for a null value, so the member's type is nullable there.
    private static string MemberOf(string source, ValueTypeModel valueType, ValueMemberModel member, bool nullableOwner) =>
        source + (valueType.IsStruct && !nullableOwner ? "." : "?.") + member.Name;

    // D-199: the same field-backed setter dispatches here. The exact type check makes the by-reference cast safe.
    private static void RenderValueTypeSetters(StringBuilder sb, List<PropertyModel> own)
    {
        if (!own.Any(static p => p.ValueType is not null))
            return;

        sb.AppendLine();
        sb.AppendLine("    /// <inheritdoc/>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.AppendLine("    protected override bool SpoTrySetValueTypeProperty<T>(int slot, ref T field, T value, out bool changed)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (slot)");
        sb.AppendLine("        {");
        foreach (var p in own)
        {
            if (p.ValueType is not { } valueType)
                continue;
            var name = SetterCalls.Identifier(p.Name);
            var fieldType = valueType.TypeExpression + (p.IsNullable ? "?" : string.Empty);
            var runtimeType = valueType.IsStruct ? fieldType : valueType.TypeExpression;
            var members = valueType.Members.Items;
            sb.Append("            case ").Append(p.Slot).AppendLine(":");
            sb.AppendLine("            {");
            sb.Append("                if (typeof(T) != typeof(").Append(runtimeType).AppendLine("))");
            sb.Append("                    throw new global::System.ArgumentException(nameof(").Append(name).AppendLine("), nameof(value));");
            sb.Append("                ref var target = ref global::System.Runtime.CompilerServices.Unsafe.As<T, ").Append(fieldType).AppendLine(">(ref field);");
            sb.Append("                var incoming = global::System.Runtime.CompilerServices.Unsafe.As<T, ").Append(fieldType).AppendLine(">(ref value);");
            sb.AppendLine("                changed = false;");
            sb.AppendLine("                if (IsLoading) { target = incoming; return true; }");
            sb.AppendLine("                var current = target;");
            for (var i = 0; i < members.Length; i++)
                sb.Append("                var d").Append(i).Append(" = !SpoValueEquals(").Append(MemberOf("current", valueType, members[i], p.IsNullable)).Append(", ")
                  .Append(MemberOf("incoming", valueType, members[i], p.IsNullable)).AppendLine(");");
            sb.Append("                changed = SpoValueChanging(").Append(p.Slot).Append(", nameof(").Append(name).Append("), current, incoming, ")
              .Append(string.Join(" || ", members.Select((_, i) => "d" + i))).AppendLine(");");
            sb.AppendLine("                if (!changed) return true;");
            sb.AppendLine("                target = incoming;");
            for (var i = 0; i < members.Length; i++)
                sb.Append("                if (d").Append(i).Append(") SpoValueMemberChanged(").Append(p.Slot + i).Append(", ").Append(MemberOf("current", valueType, members[i], p.IsNullable)).AppendLine(");");
            sb.Append("                SpoValueChanged(nameof(").Append(name).AppendLine("), current, incoming);");
            sb.AppendLine("                return true;");
            sb.AppendLine("            }");
        }
        sb.AppendLine("            default: return base.SpoTrySetValueTypeProperty(slot, ref field, value, out changed);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    // Reads the member columns into the value; a nullable property is null when every member column is NULL (the required member cannot be).
    private static void RenderValueTypeRead(StringBuilder sb, PropertyModel p, ValueTypeModel valueType)
    {
        var members = valueType.Members.Items;
        var target = "this." + (p.Access?.BackingField ?? SetterCalls.Identifier(p.Name));
        sb.Append("        if (reader.IsPresent(").Append(p.Slot).Append("))").AppendLine();
        sb.AppendLine("        {");
        for (var i = 0; i < members.Length; i++)
        {
            var type = members[i].ClrTypeExpression + (members[i].IsNullable || p.IsNullable ? "?" : string.Empty);
            var slot = p.Slot + i;
            var read = members[i].EnumUnderlyingTypeExpression is not null ? $"reader.GetEnum<{members[i].ClrTypeExpression}>({slot})" : $"reader.Get{RowMethods[members[i].ClrTypeExpression]}({slot})";
            sb.Append("            ").Append(type).Append(" m").Append(i).Append(" = ");
            if (members[i].IsNullable || p.IsNullable)
                sb.Append("reader.IsNull(").Append(slot).Append(") ? (").Append(members[i].ClrTypeExpression).Append("?)null : ");
            sb.Append(read).AppendLine(";");
        }
        if (p.IsNullable)
            sb.Append("            if (").Append(string.Join(" && ", members.Select((_, i) => "m" + i + " is null"))).Append(") ").Append(target).AppendLine(" = null; else");
        sb.Append("            ").Append(target).Append(" = new ").Append(valueType.TypeExpression).Append(" { ");
        for (var i = 0; i < members.Length; i++)
        {
            var isReference = members[i].ClrTypeExpression is "string" or "byte[]";
            sb.Append(members[i].Name).Append(" = m").Append(i)
              .Append(members[i].IsNullable || !p.IsNullable ? string.Empty : isReference ? "!" : ".GetValueOrDefault()").Append(", ");
        }
        sb.AppendLine("};");
        sb.AppendLine("        }");
    }

    // Writes the member columns; a null value writes NULL to every one.
    private static void RenderValueTypeWrite(StringBuilder sb, PropertyModel p, ValueTypeModel valueType)
    {
        var members = valueType.Members.Items;
        var source = "this." + (p.Access?.BackingField ?? SetterCalls.Identifier(p.Name));
        for (var i = 0; i < members.Length; i++)
        {
            var slot = p.Slot + i;
            var write = members[i].EnumUnderlyingTypeExpression is not null ? $"WriteEnum<{members[i].ClrTypeExpression}>" : "Write" + RowMethods[members[i].ClrTypeExpression];
            var access = MemberOf(source, valueType, members[i], p.IsNullable);
            var isReference = members[i].ClrTypeExpression is "string" or "byte[]";
            if (valueType.IsStruct && !p.IsNullable && !members[i].IsNullable && !isReference)
                sb.Append("        if (IsSlotWritten(").Append(slot).Append(", changedOnly)) writer.").Append(write).Append('(').Append(slot).Append(", ").Append(access).AppendLine(");");
            else
                sb.Append("        if (IsSlotWritten(").Append(slot).Append(", changedOnly)) { if (").Append(access).Append(" is { } v").Append(slot)
                  .Append(") writer.").Append(write).Append("(").Append(slot).Append(", v").Append(slot).Append("); else writer.WriteNull(").Append(slot).AppendLine("); }");
        }
    }
}
