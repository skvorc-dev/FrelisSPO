using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Frelis.SPO.Generators;

// Tracked setters and typed row code (D-76, D-106, D-107, D-199): special property bodies, SlotOf, ReadOwn, WriteOwn, ReadKey and their metadata binding.
public sealed partial class SpoMetadataGenerator
{
    private const string DataNamespace = "global::Frelis.SPO.Abstractions.Data";
    private const string HiddenAttribute = "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]";
    private const int IsDeletedSlot = 3;
    // The field number of Id, the first base-class field (BaseFieldNumbers in Core); base slot = field number - this (D-106).
    private const int FirstBaseFieldNumber = 1000001;

    // The members the generator writes into every entity; an own member with one of these names is SPO0013.
    private static readonly HashSet<string> GeneratedMemberNames = ["SpoSlotEnd", "SlotOf", "ReadOwn", "WriteOwn", "ReadKey", "CopyOwn", "SpoAliasesOf", "SpoTrySetValueTypeProperty"];

    // The reader and writer method suffix per mapped type (TryMapType); an enum uses GetEnum<T>/WriteEnum<T>.
    private static readonly Dictionary<string, string> RowMethods = new()
    {
        ["bool"] = "Boolean",
        ["int"] = "Int32",
        ["long"] = "Int64",
        ["decimal"] = "Decimal",
        ["double"] = "Double",
        ["string"] = "String",
        ["byte[]"] = "Bytes",
        ["global::System.Guid"] = "Guid",
        ["global::System.DateTime"] = "DateTime",
        ["global::System.DateTimeOffset"] = "DateTimeOffset",
        ["global::System.DateOnly"] = "DateOnly",
        ["global::System.TimeOnly"] = "TimeOnly",
    };

    // The key reader per key type, as BareKeyType names it (D-110).
    private static readonly Dictionary<string, string> KeyMethods = new()
    {
        ["System.Guid"] = "GetGuid",
        ["string"] = "GetString",
        ["int"] = "GetInt32",
        ["long"] = "GetInt64",
    };

    // D-76 and D-199: if a setter passes a field of this class by ref to SetPropertyValue for this property, the row code assigns that
    // field directly when its type matches. A call for a different property, an unknown name or a differently typed field cannot bind.
    // Other row assignments go through the property while the object is loading, when the setter only stores.
    private static PropertyAccess AccessOf(IPropertySymbol property, SemanticModel semanticModel, CancellationToken ct)
    {
        if (property is { IsPartialDefinition: true, PartialImplementationPart: null }
            && property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is PropertyDeclarationSyntax declaration)
        {
            string Accessor(SyntaxKind kind, string keyword) =>
                declaration.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(kind)) is { Modifiers.Count: > 0 } accessor
                    ? accessor.Modifiers.ToString() + " " + keyword
                    : keyword;
            return new PropertyAccess(
                null,
                declaration.Modifiers.ToString() + " " + property.Type.ToDisplayString(AnnotatedFormat) + " " + SetterCalls.Identifier(property.Name),
                Accessor(SyntaxKind.GetAccessorDeclaration, "get"),
                Accessor(SyntaxKind.SetAccessorDeclaration, "set"));
        }

        var implementation = property.PartialImplementationPart ?? property;
        var access = new PropertyAccess(GuardsReads: GetterGuardsReads(implementation, semanticModel, ct));
        if (implementation.SetMethod?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is not AccessorDeclarationSyntax setter
            || (setter.Body is null && setter.ExpressionBody is null)
            || setter.DescendantNodes().Any(n => n.IsKind(SyntaxKind.FieldExpression)))
            return access;

        var model = semanticModel.SyntaxTree == setter.SyntaxTree ? semanticModel : semanticModel.Compilation.GetSemanticModel(setter.SyntaxTree);
        foreach (var invocation in setter.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (SetterCalls.TargetOf(model, invocation, property.Name, ct) != SetterCalls.Target.ThisProperty)
                continue;
            foreach (var argument in invocation.ArgumentList.Arguments)
                if (argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword)
                    && model.GetSymbolInfo(argument.Expression, ct).Symbol is IFieldSymbol { IsStatic: false, IsReadOnly: false, IsImplicitlyDeclared: false } field
                    && SymbolEqualityComparer.Default.Equals(field.ContainingType, property.ContainingType)
                    && SymbolEqualityComparer.IncludeNullability.Equals(field.Type, property.Type))
                    return access with { BackingField = SetterCalls.Identifier(field.Name) };
        }
        return access;
    }

    // Only the base-class field overload on this instance can prove that this property's getter honors its read grant.
    private static bool GetterGuardsReads(IPropertySymbol property, SemanticModel semanticModel, CancellationToken ct) =>
        GuardedGetter(property, semanticModel, ct) is not null;

    private static IInvocationOperation? GuardedGetter(IPropertySymbol property, SemanticModel semanticModel, CancellationToken ct)
    {
        if (property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(ct) is not PropertyDeclarationSyntax declaration)
            return null;

        var getter = declaration.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        var expression = declaration.ExpressionBody?.Expression ?? getter?.ExpressionBody?.Expression;
        if (expression is null && getter?.Body is { Statements.Count: 1 } body
            && body.Statements[0] is ReturnStatementSyntax returned)
            expression = returned.Expression;
        if (expression is not InvocationExpressionSyntax invocation)
            return null;

        var model = semanticModel.SyntaxTree == invocation.SyntaxTree ? semanticModel : semanticModel.Compilation.GetSemanticModel(invocation.SyntaxTree);
        return model.GetOperation(invocation, ct) is IInvocationOperation
            {
                Instance: IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance },
                TargetMethod: { Name: "GetPropertyValue", Parameters.Length: 2 } method,
            } call
            && method.ContainingType.ToDisplayString() == LiteObjectType
            && method.Parameters[1].RefKind == RefKind.Ref
            && call.Arguments.Any(a => a.Parameter?.Ordinal == 0 && a.Value.ConstantValue is { HasValue: true, Value: string name }
                && name == property.Name) ? call : null;
    }

    private static void RenderRows(StringBuilder sb, EntityModel model, bool withKey = true)
    {
        var own = model.Properties.Items.Where(p => p.Slot >= 0 && p.Own).ToList();
        var allSlots = model.Properties.Items.Where(p => p.Slot >= 0).ToList();
        var slotEnd = allSlots.Count == 0 ? (model.IsFull ? FirstFullSlot : FirstLiteSlot) : allSlots.Max(p => p.Slot + p.SlotWidth);
        // D-84: a class below a persistent parent overrides the parent's row members and chains to them, and hides its constant.
        var derived = model.ChainsToRows;
        // No new protected member in a sealed class (CS0628); a sealed class has no derived class that needs them.
        var visibility = derived ? "protected" : model.IsSealed ? "private" : "protected";
        var virtualKeyword = derived ? "override " : model.IsSealed ? string.Empty : "virtual ";

        foreach (var p in own)
        {
            // Delayed values need a generated getter to load the slot.
            if (!p.IsDelayed || p.Access?.PartialHeader is not { } header)
                continue;
            // The `field` keyword keeps the declaration's initializer working (an auto-property style `= "";`). Without an initializer a
            // non-nullable reference starts as null, as a generated `= default!` field did before; CS9264 would report that in this
            // generated file, where the user cannot act on it, so it is off for the property alone.
            sb.AppendLine();
            sb.AppendLine("#pragma warning disable CS9264");
            sb.Append("    ").AppendLine(header);
            sb.AppendLine("    {");
            // The guard of field access (card P1.F10.9): one flag test while nothing is withheld.
            sb.Append("        ").Append(p.Access.GetKeyword).Append(" { SpoCheckGranted(").Append(p.Slot).Append(", nameof(").Append(SetterCalls.Identifier(p.Name))
              .AppendLine(")); return field; }");
            sb.Append("        ").Append(p.Access.SetKeyword).Append(" => SetPropertyValue(").Append(p.Slot).Append(", nameof(").Append(SetterCalls.Identifier(p.Name))
              .AppendLine("), ref field, value);");
            sb.AppendLine("    }");
            sb.AppendLine("#pragma warning restore CS9264");
        }

        sb.AppendLine();
        sb.AppendLine("    /// <summary>The first slot after this class's own fields; a derived persistent class continues there (D-106).</summary>");
        sb.Append("    ").Append(derived ? "new " : string.Empty).Append(model.IsSealed ? "private" : visibility).Append(" const int SpoSlotEnd = ").Append(slotEnd).AppendLine(";");

        sb.AppendLine();
        sb.AppendLine("    /// <inheritdoc/>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.AppendLine("    protected override int SlotOf(string propertyName)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (propertyName)");
        sb.AppendLine("        {");
        foreach (var p in own)
            sb.Append("            case nameof(").Append(SetterCalls.Identifier(p.Name)).Append("): return ").Append(p.Slot).AppendLine(";");
        sb.AppendLine("            default: return base.SlotOf(propertyName);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");

        RenderValueTypeSetters(sb, own);

        if (model.SetterHooks is { } setterHooks)
        {
            // D-106: the setter skips a hook this class does not override. The exact type is checked because a class the generator
            // never saw (derived without [SpoEntity]) may override a hook; it then falls back to the root's answer, every hook.
            var exact = $"({MetadataNamespace}.SpoHookMask){setterHooks}";
            sb.AppendLine();
            sb.AppendLine("    /// <inheritdoc/>");
            sb.AppendLine("    " + HiddenAttribute);
            sb.Append("    protected override ").Append(MetadataNamespace).Append(".SpoHookMask SpoSetterHooks => ")
              .Append(model.IsSealed ? exact : $"GetType() == typeof({model.Name}) ? {exact} : base.SpoSetterHooks").AppendLine(";");
        }

        if (model.IsNonPersistent)
        {
            // Card P1.F5b.4: a reference of a class that is never stored fixes no key of its target.
            sb.AppendLine();
            sb.AppendLine("    /// <inheritdoc/>");
            sb.AppendLine("    " + HiddenAttribute);
            sb.AppendLine("    protected override bool SpoLinksTargets => false;");
        }

        sb.AppendLine();
        sb.AppendLine("    /// <summary>Reads this class's own slots from the current row, after the base levels' slots; Core calls it while the object is loading.</summary>");
        sb.AppendLine("    /// <param name=\"reader\">The row, bound to this entity's table.</param>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.Append("    ").Append(visibility).Append(' ').Append(virtualKeyword).Append("void ReadOwn(").Append(DataNamespace).AppendLine(".ISpoRowReader reader)");
        sb.AppendLine("    {");
        sb.AppendLine(derived ? "        base.ReadOwn(reader);" : "        ReadBase(reader);");
        foreach (var p in own)
        {
            if (p.ValueType is { } valueType)
            {
                RenderValueTypeRead(sb, p, valueType);
                continue;
            }
            if (p.Reference is not null)
            {
                // Only the key is read; the target stays unloaded (D-83).
                var field = ReferenceField(p.Name);
                sb.Append("        if (reader.IsPresent(").Append(p.Slot).Append(")) { if (reader.IsNull(").Append(p.Slot).Append(")) SpoReadReference(ref ")
                  .Append(field).Append("); else SpoReadReference(ref ").Append(field).Append(", ").Append(ReadExpression(p)).AppendLine("); }");
                // D-180: a row that gives another key leaves the stored target unknown, and the field must not keep the old one.
                if (p.Reference.BackingField is { } backing)
                    sb.Append("        this.").Append(backing).Append(" = this.").Append(field).AppendLine(".Target!;");
                continue;
            }
            var target = "this." + (p.Access?.BackingField ?? SetterCalls.Identifier(p.Name));
            var read = ReadExpression(p);
            sb.Append("        if (reader.IsPresent(").Append(p.Slot).Append(")) ").Append(target).Append(" = ");
            if (p.IsNullable)
                sb.Append("reader.IsNull(").Append(p.Slot).Append(") ? (").Append(p.ClrTypeExpression).Append("?)null : ");
            sb.Append(read).AppendLine(";");
        }
        sb.AppendLine("    }");

        sb.AppendLine();
        sb.AppendLine("    /// <summary>Writes this class's own slots in slot order, after the base levels' slots.</summary>");
        sb.AppendLine("    /// <param name=\"writer\">The statement parameters, bound to this entity's table.</param>");
        sb.AppendLine("    /// <param name=\"changedOnly\">True writes only the slots whose change bit is set (an update); false writes every slot (an insert).</param>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.Append("    ").Append(visibility).Append(' ').Append(virtualKeyword).Append("void WriteOwn(").Append(DataNamespace).AppendLine(".ISpoRowWriter writer, bool changedOnly)");
        sb.AppendLine("    {");
        sb.AppendLine(derived ? "        base.WriteOwn(writer, changedOnly);" : "        WriteBase(writer, changedOnly);");
        foreach (var p in own)
        {
            if (p.ValueType is { } valueType)
            {
                RenderValueTypeWrite(sb, p, valueType);
                continue;
            }
            if (p.Reference is not null)
            {
                // The target's Id, or NULL (D-83).
                var field = ReferenceField(p.Name);
                sb.Append("        if (IsSlotWritten(").Append(p.Slot).Append(", changedOnly)) { if (").Append(field).Append(".HasKey) writer.").Append(WriteMethod(p))
                  .Append('(').Append(p.Slot).Append(", ").Append(field).Append(".Key); else writer.WriteNull(").Append(p.Slot).AppendLine("); }");
                continue;
            }
            var source = "this." + (p.Access?.BackingField ?? SetterCalls.Identifier(p.Name));
            var write = WriteMethod(p);
            sb.Append("        if (IsSlotWritten(").Append(p.Slot).Append(", changedOnly)) ");
            // A reference type can hold null even when it is declared non-nullable (a string not yet set), so it is checked as well.
            if (p.IsNullable || IsReferenceType(p))
                sb.Append("{ if (").Append(source).Append(" is { } v").Append(p.Slot).Append(") writer.").Append(write).Append('(').Append(p.Slot)
                  .Append(", v").Append(p.Slot).Append("); else writer.WriteNull(").Append(p.Slot).AppendLine("); }");
            else
                sb.Append("writer.").Append(write).Append('(').Append(p.Slot).Append(", ").Append(source).AppendLine(");");
        }
        sb.AppendLine("    }");

        // Card P1.F5b.1: a nested ObjectSpace's copy takes the values of the parent's instance, slot by slot, without reflection.
        sb.AppendLine();
        sb.AppendLine("    /// <summary>Copies this class's own slots from the parent ObjectSpace's instance; a reference is copied as its key, a collection not at all.</summary>");
        sb.AppendLine("    /// <param name=\"source\">The instance of the same class to copy from.</param>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.AppendLine("    protected override void CopyOwn(" + EntitiesGlobal + ".SPOLiteObject source)");
        sb.AppendLine("    {");
        sb.AppendLine("        base.CopyOwn(source);");
        if (own.Count > 0)
            sb.Append("        var copyOf = (").Append(model.Name).AppendLine(")source;");
        foreach (var p in own)
        {
            sb.Append("        if (SpoCanCopy(source, ").Append(p.Slot).Append(")) ");
            if (p.Reference is not null)
            {
                var field = ReferenceField(p.Name);
                sb.Append("SpoCopyReference(ref ").Append(field).Append(", in copyOf.").Append(field).AppendLine(");");
                if (p.Reference.BackingField is { } backing)
                    sb.Append("        this.").Append(backing).Append(" = this.").Append(field).AppendLine(".Target!;");
                continue;
            }
            var name = p.Access?.BackingField ?? SetterCalls.Identifier(p.Name);
            sb.Append("this.").Append(name).Append(" = copyOf.").Append(name).AppendLine(";");
        }
        sb.AppendLine("    }");

        if (!withKey)
            return;
        sb.AppendLine();
        sb.AppendLine("    /// <summary>Reads only the key (slot 0) and, on a class with the full base, the soft-delete flag, before any object is created.</summary>");
        sb.AppendLine("    /// <param name=\"reader\">The row, bound to this entity's table.</param>");
        sb.AppendLine("    /// <param name=\"isDeleted\">Whether the row is soft-deleted; always false without a soft-delete column.</param>");
        sb.AppendLine("    /// <returns>The key.</returns>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.Append("    private static object ReadKey(").Append(DataNamespace).AppendLine(".ISpoRowReader reader, out bool isDeleted)");
        sb.AppendLine("    {");
        sb.Append("        isDeleted = ").Append(model.IsFull ? $"reader.IsPresent({IsDeletedSlot}) && reader.GetBoolean({IsDeletedSlot})" : "false").AppendLine(";");
        sb.Append("        return reader.").Append(KeyMethods[model.KeyType]).AppendLine("(0);");
        sb.AppendLine("    }");
    }

    // D-107: the metadata binds the typed row code through delegates written inside the class, so Core reaches ReadKey, ReadOwn and
    // WriteOwn without reflection even where they are private (a sealed class). Slots follow the metadata's property order: an own field
    // has the slot D-106 gave it; an inherited base-class field has the base class's slot, which is its field number minus the first one.
    // Card P1.F14.2: the Guid actor ids (1000013 to 1000015) take the slots right behind the eight fields of 1000001 to 1000009; the numbers
    // between them are the hidden tenant, company and type columns, which have no property.
    private static int BaseSlotOf(int number) => number >= 1000013 ? number - 1000013 + 9 : number - FirstBaseFieldNumber;

    private static void RenderRowAccess(StringBuilder sb, EntityModel model)
    {
        var slots = model.Properties.Items.Select(p => p.Slot >= 0 ? p.Slot : p.Number >= FirstBaseFieldNumber ? BaseSlotOf(p.Number) : -1);
        sb.Append("        Rows = new ").Append(DataNamespace).AppendLine(".SpoRowAccess(");
        sb.AppendLine("            ReadKey,");
        sb.Append("            static (o, r) => ((").Append(model.Name).AppendLine(")o).ReadOwn(r),");
        sb.Append("            static (o, w, c) => ((").Append(model.Name).AppendLine(")o).WriteOwn(w, c),");
        sb.Append("            new int[] { ").Append(string.Join(", ", slots)).AppendLine(" }),");
    }

    private static string ReadExpression(PropertyModel p) =>
        p.EnumUnderlyingTypeExpression is not null
            ? $"reader.GetEnum<{p.ClrTypeExpression}>({p.Slot})"
            : $"reader.Get{RowMethods[p.ClrTypeExpression]}({p.Slot})";

    private static string WriteMethod(PropertyModel p) =>
        p.EnumUnderlyingTypeExpression is not null ? $"WriteEnum<{p.ClrTypeExpression}>" : "Write" + RowMethods[p.ClrTypeExpression];

    private static bool IsReferenceType(PropertyModel p) => p.ClrTypeExpression is "string" or "byte[]";
}
