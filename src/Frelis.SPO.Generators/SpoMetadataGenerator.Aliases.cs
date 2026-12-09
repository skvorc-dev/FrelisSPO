using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Frelis.SPO.Generators;

// Alias properties (D-83, cards P1.F5e.2a, P1.F5e.2b, P1.F5e.5): [SpoAlias] on a get-only, expression-bodied property of an entity class.
// The body is checked against a whitelist (conditions, comparisons, arithmetic with integer range proof, ?:, ??, aliases over aliases) and
// written again as a lambda literal over a parameter of the class, so the C# compiler builds the expression tree that a query substitutes;
// in memory the body runs as the user wrote it. Anything outside the whitelist is an error at the construct, never a guess.
public sealed partial class SpoMetadataGenerator
{
    private const string AliasAttribute = "Frelis.SPO.Abstractions.Metadata.SpoAliasAttribute";

    // The lambda parameter of the emitted tree. Constants are written fully qualified, so no name in the body can resolve to it by accident.
    private const string AliasParameter = "__x";

    // SPO0153 for a [SpoAlias] property whose class is not an entity class at all; the entity, non-persistent and base classes report their own.
    private static DiagnosticInfo? StrayAlias(GeneratorAttributeSyntaxContext context)
    {
        if (context.TargetSymbol is not IPropertySymbol { ContainingType: { } owner } property
            || NavigationAttribute(owner, EntityAttribute) is not null || NavigationAttribute(owner, NonPersistentAttribute) is not null
            || NavigationAttribute(owner, BaseClassAttribute) is not null)
            return null;
        var location = property.Locations.Length > 0 ? LocationInfo.From(property.Locations[0]) : LocationInfo.From(owner.Locations[0]);
        return new DiagnosticInfo(Diagnostics.AliasClass, location, Args(owner.ToDisplayString(), property.Name));
    }

    /// <summary>Whether the property carries <c>[SpoAlias]</c>.</summary>
    private static bool IsAlias(IPropertySymbol property) => NavigationAttribute(property, AliasAttribute) is not null;

    /// <summary>Whether <paramref name="type"/> is an allowed return type for a <c>[SpoAlias]</c> property (single-column scalar, not byte[] or value type).</summary>
    private static bool IsAllowedAliasType(ITypeSymbol type) =>
        type is not IArrayTypeSymbol
        && ValueTypeSymbolOf(type) is null
        && TryMapType(type, out _, out _, out _, out _);

    /// <summary>
    /// Reads the <c>[SpoAlias]</c> properties of the class (SPO0150–SPO0169). An alias with an error is reported once, at the first construct that
    /// breaks a rule, and left out. <paramref name="rootEntity"/> is false for a non-persistent class and a base class (card P1.F5e.5: a class with a persistent
    /// parent declares aliases, which may read the stored fields it inherits).
    /// </summary>
    private static List<AliasModel> AnalyzeAliases(INamedTypeSymbol symbol, string displayName, LocationInfo classLocation, bool rootEntity,
        SemanticModel semanticModel, List<DiagnosticInfo> diagnostics, CancellationToken ct)
    {
        var aliases = new List<AliasModel>();
        foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (!IsAlias(property))
                continue;
            var location = LocationOf(property, classLocation);
            var where = Args(displayName, property.Name);
            if (!rootEntity)
            {
                diagnostics.Add(new(Diagnostics.AliasClass, location, where));
                continue;
            }
            if (NavigationAttribute(property, FieldAttribute) is not null)
            {
                diagnostics.Add(new(Diagnostics.AliasIsField, location, where));
                continue;
            }
            var declaration = property.DeclaringSyntaxReferences.Length == 1 ? property.DeclaringSyntaxReferences[0].GetSyntax(ct) as PropertyDeclarationSyntax : null;
            if (declaration?.ExpressionBody is not { } body || property.IsStatic || property.IsIndexer || property.SetMethod is not null
                || property.IsAbstract || property.IsVirtual || property.IsOverride || property.IsExtern || property.ReturnsByRef || property.ReturnsByRefReadonly
                || property.IsPartialDefinition || property.PartialDefinitionPart is not null)
            {
                diagnostics.Add(new(Diagnostics.AliasShape, location, where));
                continue;
            }
            if (!IsAllowedAliasType(property.Type))
            {
                diagnostics.Add(new(Diagnostics.AliasNotBool, location, Args(displayName, property.Name, property.Type.ToDisplayString())));
                continue;
            }
            var model = semanticModel.SyntaxTree == body.SyntaxTree ? semanticModel : semanticModel.Compilation.GetSemanticModel(body.SyntaxTree);
            var reader = new AliasReader(model, symbol, displayName, property.Name, ct);
            var text = reader.Read(body.Expression, property.Type);
            if (reader.Error is { } error)
                diagnostics.Add(error);
            else if (text is not null)
                aliases.Add(new AliasModel(property.Name, property.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), new([.. reader.Inputs]), text));
        }
        return aliases;
    }

    /// <summary>The <c>Aliases</c> member of the metadata initializer: one lambda literal per alias, which the compiler turns into an expression tree.</summary>
    private static void RenderAliasMetadata(StringBuilder sb, EntityModel model)
    {
        if (model.Aliases.Items.Length == 0)
            return;
        sb.Append("        Aliases = new ").Append(MetadataNamespace).AppendLine(".AliasMetadata[]");
        sb.AppendLine("        {");
        foreach (var alias in model.Aliases.Items)
            sb.Append("            new ").Append(MetadataNamespace).Append(".AliasMetadata(").Append(SymbolDisplay.FormatLiteral(alias.Name, quote: true))
              .Append(", typeof(").Append(alias.TypeName).Append("), new string[] { ").Append(string.Join(", ", alias.Inputs.Items.Select(i => SymbolDisplay.FormatLiteral(i, quote: true))))
              .Append(" }, static () => (global::System.Linq.Expressions.Expression<global::System.Func<").Append(model.Name).Append(", ").Append(alias.TypeName).Append(">>)(")
              .Append(AliasParameter).Append(" => ").Append(alias.Body).AppendLine(")),");
        sb.AppendLine("        },");
    }

    /// <summary>The override that names the aliases reading each input, so <c>PropertyChanged</c> is raised for them too; inputs with the same aliases share one array.</summary>
    private static void RenderAliasesOf(StringBuilder sb, EntityModel model)
    {
        if (model.Aliases.Items.Length == 0)
            return;
        var readers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var inputs = new List<string>();
        foreach (var alias in model.Aliases.Items)
            foreach (var input in alias.Inputs.Items)
            {
                if (!readers.TryGetValue(input, out var names))
                {
                    readers[input] = names = [];
                    inputs.Add(input);
                }
                if (!names.Contains(alias.Name))
                    names.Add(alias.Name);
            }
        var groups = inputs.GroupBy(i => string.Join(",", readers[i]), StringComparer.Ordinal).ToList();
        var inherits = model.Hierarchy is not null;

        sb.AppendLine();
        for (var g = 0; g < groups.Count; g++)
            sb.Append("    private static readonly string[] __SpoAliasesOf").Append(g).Append(" = new string[] { ")
              .Append(string.Join(", ", readers[groups[g].First()].Select(n => SymbolDisplay.FormatLiteral(n, quote: true)))).AppendLine(" };");
        sb.AppendLine();
        sb.AppendLine("    /// <inheritdoc/>");
        sb.AppendLine("    " + HiddenAttribute);
        sb.AppendLine("    protected override string[]? SpoAliasesOf(string propertyName) => propertyName switch");
        sb.AppendLine("    {");
        if (inherits)
            for (var i = 0; i < inputs.Count; i++)
                sb.Append("        ").Append(SymbolDisplay.FormatLiteral(inputs[i], quote: true)).Append(" => __SpoAliasesWithBase").Append(i).Append(" ??= __SpoAliasesJoin(__SpoAliasesOf")
                  .Append(groups.FindIndex(g => g.Contains(inputs[i], StringComparer.Ordinal))).AppendLine(", base.SpoAliasesOf(propertyName)),");
        else
            for (var g = 0; g < groups.Count; g++)
                sb.Append("        ").Append(string.Join(" or ", groups[g].Select(i => SymbolDisplay.FormatLiteral(i, quote: true)))).Append(" => __SpoAliasesOf").Append(g).AppendLine(",");
        sb.AppendLine("        _ => base.SpoAliasesOf(propertyName),");
        sb.AppendLine("    };");
        if (!inherits)
            return;
        sb.AppendLine();
        for (var i = 0; i < inputs.Count; i++)
            sb.Append("    private static string[]? __SpoAliasesWithBase").Append(i).AppendLine(";");
        sb.AppendLine();
        sb.AppendLine("    private static string[] __SpoAliasesJoin(string[] own, string[]? inherited) =>");
        sb.AppendLine("        inherited is null ? own : global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Concat(own, inherited));");
    }

    /// <summary>Exact integer interval for the 32-bit int range proof (card P1.F5e.2b).</summary>
    private readonly record struct IntRange(decimal Min, decimal Max)
    {
        public static readonly decimal IntMin = int.MinValue;
        public static readonly decimal IntMax = int.MaxValue;
        public static readonly IntRange Int32 = new(IntMin, IntMax);

        public bool FitsInt32 => Min >= IntMin && Max <= IntMax;
        public bool IsEmpty => Min > Max;

        public static IntRange Point(decimal value) => new(value, value);

        public static IntRange? FromType(ITypeSymbol? type)
        {
            if (type is null)
                return null;
            var u = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : type;
            return u.SpecialType switch
            {
                SpecialType.System_Byte => new(byte.MinValue, byte.MaxValue),
                SpecialType.System_SByte => new(sbyte.MinValue, sbyte.MaxValue),
                SpecialType.System_Int16 => new(short.MinValue, short.MaxValue),
                SpecialType.System_UInt16 => new(ushort.MinValue, ushort.MaxValue),
                SpecialType.System_Int32 => Int32,
                _ => null,
            };
        }

        public static IntRange? Add(IntRange a, IntRange b)
        {
            try { return new(a.Min + b.Min, a.Max + b.Max); }
            catch (OverflowException) { return null; }
        }

        public static IntRange? Subtract(IntRange a, IntRange b)
        {
            try { return new(a.Min - b.Max, a.Max - b.Min); }
            catch (OverflowException) { return null; }
        }

        public static IntRange? Multiply(IntRange a, IntRange b)
        {
            try
            {
                var p1 = a.Min * b.Min;
                var p2 = a.Min * b.Max;
                var p3 = a.Max * b.Min;
                var p4 = a.Max * b.Max;
                var min = Math.Min(Math.Min(p1, p2), Math.Min(p3, p4));
                var max = Math.Max(Math.Max(p1, p2), Math.Max(p3, p4));
                return new(min, max);
            }
            catch (OverflowException) { return null; }
        }

        public static IntRange? Divide(IntRange numerator, IntRange divisor)
        {
            if (divisor.Min <= 0 && divisor.Max >= 0)
                return null;
            var first = decimal.Truncate(numerator.Min / divisor.Min);
            var second = decimal.Truncate(numerator.Min / divisor.Max);
            var third = decimal.Truncate(numerator.Max / divisor.Min);
            var fourth = decimal.Truncate(numerator.Max / divisor.Max);
            return new(Math.Min(Math.Min(first, second), Math.Min(third, fourth)), Math.Max(Math.Max(first, second), Math.Max(third, fourth)));
        }

        public static IntRange Negate(IntRange a) => new(-a.Max, -a.Min);

        public static IntRange Union(IntRange a, IntRange b) => new(Math.Min(a.Min, b.Min), Math.Max(a.Max, b.Max));

        public static IntRange Intersect(IntRange a, IntRange b) => new(Math.Max(a.Min, b.Min), Math.Min(a.Max, b.Max));
    }

    /// <summary>One value expression or operand: rewritten text, CLR type, whether it reads any input, whether it is the null literal, and its proven integer interval if numeric.</summary>
    private readonly record struct AliasOperand(bool HasInput, string Text, ITypeSymbol? Type, bool IsNull, string Name, IntRange? Range);

    /// <summary>Checks one alias body against the whitelist and writes it again over the lambda parameter; the first broken rule stops it.</summary>
    private sealed class AliasReader(SemanticModel model, INamedTypeSymbol owner, string displayName, string aliasName, CancellationToken ct)
    {
        private readonly HashSet<string> visiting = new(StringComparer.Ordinal) { aliasName };

        public DiagnosticInfo? Error { get; private set; }

        /// <summary>The names of the stored inputs the body reads, in the order of their first use.</summary>
        public List<string> Inputs { get; } = [];

        public string? Read(ExpressionSyntax body, ITypeSymbol returnType)
        {
            // The database raises an overflow error where C# may wrap, so an explicit context is refused wherever it stands.
            if (body.DescendantNodesAndSelf().OfType<CheckedExpressionSyntax>().FirstOrDefault() is { } context)
                return Fail(Diagnostics.AliasChecked, context.Keyword.GetLocation(), context.Keyword.Text);

            var emptyBounds = new Dictionary<string, IntRange>(StringComparer.Ordinal);
            if (returnType.SpecialType == SpecialType.System_Boolean)
                return Condition(body, emptyBounds);
            return Value(body, emptyBounds)?.Text;
        }

        // A boolean condition: the body of a bool alias, the test of ?:, and every operand of &&, || and !.
        private string? Condition(ExpressionSyntax expression, Dictionary<string, IntRange> bounds)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return Condition(parenthesized.Expression, bounds) is { } inner ? "(" + inner + ")" : null;
                case PrefixUnaryExpressionSyntax negation when negation.IsKind(SyntaxKind.LogicalNotExpression):
                    return Condition(negation.Operand, bounds) is { } operand ? "!" + operand : null;
                case BinaryExpressionSyntax logical when logical.IsKind(SyntaxKind.LogicalAndExpression) || logical.IsKind(SyntaxKind.LogicalOrExpression):
                    if (Condition(logical.Left, bounds) is not { } left)
                        return null;
                    var rightBounds = logical.IsKind(SyntaxKind.LogicalAndExpression) ? NarrowTrue(logical.Left, bounds) : bounds;
                    return Condition(logical.Right, rightBounds) is { } right ? left + " " + logical.OperatorToken.Text + " " + right : null;
                case BinaryExpressionSyntax comparison when IsComparison(comparison):
                    return Comparison(comparison, bounds);
                case ConditionalExpressionSyntax conditional:
                    return Conditional(conditional, bounds)?.Text;
                case BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression):
                    return Coalesce(coalesce, bounds)?.Text;
            }
            if (Value(expression, bounds) is not { } value)
                return null;
            if (value.HasInput && value.Type?.SpecialType == SpecialType.System_Boolean)
                return value.Text;
            return Fail(Diagnostics.AliasCondition, expression.GetLocation());
        }

        private string? Comparison(BinaryExpressionSyntax comparison, Dictionary<string, IntRange> bounds)
        {
            var op = comparison.OperatorToken.Text;
            // A comparison of comparisons ((A > 1) == (B > 2)) has no single value to compare; it is refused rather than rewritten.
            if (IsCondition(comparison.Left) || IsCondition(comparison.Right))
                return Fail(Diagnostics.AliasComparison, comparison.OperatorToken.GetLocation(), op);
            if (Value(comparison.Left, bounds) is not { } left || Value(comparison.Right, bounds) is not { } right)
                return null;
            if (!left.HasInput && !right.HasInput)
                return Fail(Diagnostics.AliasComparison, comparison.OperatorToken.GetLocation(), op);
            var ordering = !comparison.IsKind(SyntaxKind.EqualsExpression) && !comparison.IsKind(SyntaxKind.NotEqualsExpression);
            foreach (var (side, other) in new[] { (left, right), (right, left) })
            {
                if (!side.HasInput || side.Type is null)
                    continue;
                var type = Underlying(side.Type);
                // Enums are stored as numbers or as text (TY-03) and Guids sort differently on each provider, so only equality means the same everywhere.
                if (ordering && (type.TypeKind == TypeKind.Enum || type.ToDisplayString() == "System.Guid"))
                    return Fail(Diagnostics.AliasOrdering, comparison.OperatorToken.GetLocation(), type.ToDisplayString(), op);
                // C# compares arrays by reference, a database by content; only the null test means the same in both.
                if (type is IArrayTypeSymbol && !other.IsNull)
                    return Fail(Diagnostics.AliasBytesCompared, comparison.GetLocation(), side.Name);
            }
            return left.Text + " " + op + " " + right.Text;
        }

        private AliasOperand? Value(ExpressionSyntax expression, Dictionary<string, IntRange> bounds)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return Value(parenthesized.Expression, bounds) is { } inner ? inner with { Text = "(" + inner.Text + ")" } : null;
                case LiteralExpressionSyntax literal:
                    return Literal(literal);
                case DefaultExpressionSyntax defaultOf when model.GetTypeInfo(defaultOf.Type, ct).Type is { } type:
                    return new AliasOperand(false, "default(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")", type, false, "default",
                        IsIntegerType(type) ? IntRange.Point(0) : null);
                case PrefixUnaryExpressionSyntax sign when sign.IsKind(SyntaxKind.UnaryMinusExpression) || sign.IsKind(SyntaxKind.UnaryPlusExpression):
                    return UnaryArithmetic(sign, bounds);
                case BinaryExpressionSyntax arith when arith.Kind() is SyntaxKind.AddExpression or SyntaxKind.SubtractExpression
                    or SyntaxKind.MultiplyExpression or SyntaxKind.DivideExpression:
                    return BinaryArithmetic(arith, bounds);
                case ConditionalExpressionSyntax conditional:
                    return Conditional(conditional, bounds);
                case BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression):
                    return Coalesce(coalesce, bounds);
                case CastExpressionSyntax cast:
                    return WideningCast(cast, bounds);
                case IdentifierNameSyntax or MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression }:
                    return Member(expression, bounds);
                case InvocationExpressionSyntax invocation:
                    return ScalarCall(invocation, bounds);
                case ThisExpressionSyntax or BaseExpressionSyntax:
                    Fail(Diagnostics.AliasForeignMember, expression.GetLocation(), expression.ToString());
                    return null;
                default:
                    Fail(Diagnostics.AliasConstruct, expression.GetLocation(), ConstructOf(expression));
                    return null;
            }
        }

        private AliasOperand Literal(LiteralExpressionSyntax literal)
        {
            var type = model.GetTypeInfo(literal, ct).Type;
            IntRange? range = null;
            if (literal.IsKind(SyntaxKind.NumericLiteralExpression) && model.GetConstantValue(literal, ct) is { HasValue: true, Value: { } val })
                range = TryNumericConstant(val);
            return new AliasOperand(false, literal.Token.Text, type, literal.IsKind(SyntaxKind.NullLiteralExpression), literal.Token.Text, range);
        }

        private AliasOperand? UnaryArithmetic(PrefixUnaryExpressionSyntax sign, Dictionary<string, IntRange> bounds)
        {
            if (sign.Operand.IsKind(SyntaxKind.NumericLiteralExpression))
            {
                var type = model.GetTypeInfo(sign, ct).Type;
                IntRange? range = model.GetConstantValue(sign, ct) is { HasValue: true, Value: { } val } ? TryNumericConstant(val) : null;
                return new AliasOperand(false, sign.OperatorToken.Text + ((LiteralExpressionSyntax)sign.Operand).Token.Text, type, false, sign.OperatorToken.Text, range);
            }
            if (Value(sign.Operand, bounds) is not { } operand)
                return null;
            var resultType = model.GetTypeInfo(sign, ct).Type ?? operand.Type;
            if (resultType is null)
                return FailOperand(Diagnostics.AliasConstruct, sign.GetLocation(), sign.OperatorToken.Text);
            var underlying = Underlying(resultType);
            if (underlying.SpecialType == SpecialType.System_Int64)
                return FailOperand(Diagnostics.AliasLongArithmetic, sign.OperatorToken.GetLocation(), sign.OperatorToken.Text);
            if (underlying.SpecialType == SpecialType.System_Decimal)
                return new AliasOperand(operand.HasInput, sign.OperatorToken.Text + "(" + operand.Text + ")", resultType, false, sign.OperatorToken.Text, null);
            if (underlying.SpecialType == SpecialType.System_Int32)
            {
                var r = operand.Range ?? IntRange.FromType(operand.Type);
                if (r is null)
                    return FailOperand(Diagnostics.AliasIntOverflow, sign.OperatorToken.GetLocation(), sign.OperatorToken.Text);
                var resultRange = sign.IsKind(SyntaxKind.UnaryMinusExpression) ? IntRange.Negate(r.Value) : r.Value;
                if (!resultRange.FitsInt32)
                    return FailOperand(Diagnostics.AliasIntOverflow, sign.OperatorToken.GetLocation(), sign.OperatorToken.Text);
                return new AliasOperand(operand.HasInput, sign.OperatorToken.Text + "(" + operand.Text + ")", resultType, false, sign.OperatorToken.Text, resultRange);
            }
            return FailOperand(Diagnostics.AliasConstruct, sign.OperatorToken.GetLocation(), sign.OperatorToken.Text);
        }

        private AliasOperand? BinaryArithmetic(BinaryExpressionSyntax arith, Dictionary<string, IntRange> bounds)
        {
            var op = arith.OperatorToken.Text;
            var resultType = model.GetTypeInfo(arith, ct).Type;
            if (resultType is null)
                return FailOperand(Diagnostics.AliasConstruct, arith.OperatorToken.GetLocation(), op);
            var underlying = Underlying(resultType);
            if (underlying.SpecialType == SpecialType.System_String && arith.IsKind(SyntaxKind.AddExpression))
                return StringConcat(arith, resultType, bounds);
            // No arithmetic on 64-bit long (card P1.F5e.2b).
            if (underlying.SpecialType == SpecialType.System_Int64)
                return FailOperand(Diagnostics.AliasLongArithmetic, arith.OperatorToken.GetLocation(), op);
            if (underlying.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Decimal))
                return FailOperand(Diagnostics.AliasConstruct, arith.OperatorToken.GetLocation(), op);

            if (Value(arith.Left, bounds) is not { } left || Value(arith.Right, bounds) is not { } right)
                return null;
            // Also check operands for long (e.g. long? + int -> long?).
            if ((left.Type is not null && Underlying(left.Type).SpecialType == SpecialType.System_Int64)
                || (right.Type is not null && Underlying(right.Type).SpecialType == SpecialType.System_Int64))
                return FailOperand(Diagnostics.AliasLongArithmetic, arith.OperatorToken.GetLocation(), op);

            if (underlying.SpecialType == SpecialType.System_Decimal)
                return arith.IsKind(SyntaxKind.DivideExpression)
                    ? FailOperand(Diagnostics.AliasConstruct, arith.OperatorToken.GetLocation(), op)
                    : new AliasOperand(left.HasInput || right.HasInput, "(" + left.Text + " " + op + " " + right.Text + ")", resultType, false, op, null);

            // 32-bit int arithmetic: prove the result cannot leave [int.MinValue, int.MaxValue].
            var divides = arith.IsKind(SyntaxKind.DivideExpression);
            // SQL can reorder conditions, so a safe division cannot depend on the guard of a surrounding branch.
            if (divides && right.HasInput)
                return FailOperand(Diagnostics.AliasConstruct, arith.GetLocation(), op);
            var leftRange = divides && left.HasInput ? IntRange.FromType(left.Type) : left.Range ?? IntRange.FromType(left.Type);
            var rightRange = right.Range ?? IntRange.FromType(right.Type);
            if (leftRange is null || rightRange is null)
                return FailOperand(Diagnostics.AliasIntOverflow, arith.OperatorToken.GetLocation(), op);

            var resultRange = arith.Kind() switch
            {
                SyntaxKind.AddExpression => IntRange.Add(leftRange.Value, rightRange.Value),
                SyntaxKind.SubtractExpression => IntRange.Subtract(leftRange.Value, rightRange.Value),
                SyntaxKind.MultiplyExpression => IntRange.Multiply(leftRange.Value, rightRange.Value),
                SyntaxKind.DivideExpression => IntRange.Divide(leftRange.Value, rightRange.Value),
                _ => null,
            };
            if (resultRange is not { FitsInt32: true })
                return FailOperand(Diagnostics.AliasIntOverflow, arith.OperatorToken.GetLocation(), op);

            return new AliasOperand(left.HasInput || right.HasInput, "(" + left.Text + " " + op + " " + right.Text + ")", resultType, false, op, resultRange);
        }

        private AliasOperand? StringConcat(BinaryExpressionSyntax expression, ITypeSymbol resultType, Dictionary<string, IntRange> bounds)
        {
            if (Value(expression.Left, bounds) is not { } left || Value(expression.Right, bounds) is not { } right)
                return null;
            if ((!left.IsNull && left.Type?.SpecialType != SpecialType.System_String)
                || (!right.IsNull && right.Type?.SpecialType != SpecialType.System_String))
                return FailOperand(Diagnostics.AliasConstruct, expression.OperatorToken.GetLocation(), expression.OperatorToken.Text);
            var first = left.IsNull ? "(string?)null" : left.Text;
            var second = right.IsNull ? "(string?)null" : right.Text;
            return new AliasOperand(left.HasInput || right.HasInput, "(" + first + " + " + second + ")", resultType, false, "+", null);
        }

        private AliasOperand? ScalarCall(InvocationExpressionSyntax invocation, Dictionary<string, IntRange> bounds)
        {
            if (invocation is { Expression: MemberAccessExpressionSyntax receiver, ArgumentList.Arguments.Count: 0 }
                && model.GetSymbolInfo(invocation, ct).Symbol is IMethodSymbol { Name: "Trim", ContainingType.SpecialType: SpecialType.System_String, IsStatic: false }
                && IsNonNullReceiver(receiver.Expression))
            {
                var value = Value(receiver.Expression, bounds);
                return value is { } input ? input with { Text = "(" + input.Text + ").Trim()" } : null;
            }
            if (model.GetSymbolInfo(invocation, ct).Symbol is IMethodSymbol method
                && (method.ReducedFrom ?? method).ContainingType.ToDisplayString() == "System.Linq.Enumerable"
                && method.Name is "Sum" or "Count")
                return CollectionCall(invocation, method);
            return FailOperand(Diagnostics.AliasCall, invocation.GetLocation(), CallName(invocation));
        }

        private AliasOperand? CollectionCall(InvocationExpressionSyntax invocation, IMethodSymbol method)
        {
            var args = invocation.ArgumentList.Arguments;
            var reduced = method.ReducedFrom is not null;
            var source = reduced ? (invocation.Expression as MemberAccessExpressionSyntax)?.Expression
                : args.Count > 0 ? args[0].Expression : null;
            var firstOperand = reduced ? 0 : 1;
            if (source is null || CollectionInput(source) is not { } collection)
                return FailOperand(Diagnostics.AliasCall, invocation.GetLocation(), method.Name);
            if (method.Name == "Count" && args.Count == firstOperand)
                return CollectionOperand(collection, method.ReturnType, "Count", null);
            if (method.Name != "Sum" || args.Count != firstOperand + 1
                || args[firstOperand].Expression is not LambdaExpressionSyntax lambda)
                return FailOperand(Diagnostics.AliasCall, invocation.GetLocation(), method.Name);
            var parameter = lambda switch
            {
                SimpleLambdaExpressionSyntax simple => simple.Parameter,
                ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 1 } parenthesized => parenthesized.ParameterList.Parameters[0],
                _ => null,
            };
            if (parameter is null || lambda.Body is not MemberAccessExpressionSyntax field
                || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(field.Expression, ct).Symbol, model.GetDeclaredSymbol(parameter, ct))
                || model.GetSymbolInfo(field, ct).Symbol is not IPropertySymbol { IsStatic: false } property)
                return FailOperand(Diagnostics.AliasCall, invocation.GetLocation(), method.Name);

            var declared = property.PartialDefinitionPart ?? property;
            var location = field.GetLocation();
            var key = declared.Name == "Id" && declared.ContainingType.OriginalDefinition.Name == "SPOLiteObject"
                && declared.ContainingType.ContainingNamespace.ToDisplayString() == "Frelis.SPO.Abstractions.Entities";
            if ((!key && NavigationAttribute(declared, FieldAttribute) is null)
                || NavigationAttribute(declared, AssociationAttribute) is not null || NavigationAttribute(declared, KeyOfAttribute) is not null)
                return FailOperand(Diagnostics.AliasInputNotStored, location, declared.Name);
            if (IsDelayed(declared))
                return FailOperand(Diagnostics.AliasInputDelayed, location, declared.Name);
            if (ProtectionOf(declared) is not null)
                return FailOperand(Diagnostics.AliasInputProtected, location, declared.Name);
            return CollectionOperand(collection, method.ReturnType, "Sum", declared.Name);
        }

        private IPropertySymbol? CollectionInput(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
                expression = parenthesized.Expression;
            if (expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax })
                || model.GetSymbolInfo(expression, ct).Symbol is not IPropertySymbol { IsStatic: false } property)
                return null;
            var declared = property.PartialDefinitionPart ?? property;
            return CollectionElement(declared.Type) is not null && NavigationAttribute(declared, AssociationAttribute) is not null
                && (SymbolEqualityComparer.Default.Equals(declared.ContainingType, owner) || IsPersistentAncestor(owner, declared.ContainingType))
                ? declared : null;
        }

        private AliasOperand CollectionOperand(IPropertySymbol collection, ITypeSymbol type, string method, string? field)
        {
            if (!Inputs.Contains(collection.Name))
                Inputs.Add(collection.Name);
            var source = AliasParameter + "." + SetterCalls.Identifier(collection.Name);
            var selector = field is null ? string.Empty : ", __child => __child." + SetterCalls.Identifier(field);
            return new AliasOperand(true, "global::System.Linq.Enumerable." + method + "(" + source + selector + ")", type, false, method,
                method == "Count" ? new IntRange(0, int.MaxValue) : IntRange.FromType(type));
        }

        private bool IsNonNullReceiver(ExpressionSyntax receiver) =>
            !receiver.IsKind(SyntaxKind.SuppressNullableWarningExpression)
            && model.GetTypeInfo(receiver, ct).Nullability.FlowState == NullableFlowState.NotNull;

        private static bool IsDatePart(IPropertySymbol property) => property.ContainingType.ToDisplayString() switch
        {
            "System.DateTime" => property.Name is "Date" or "Year" or "Month" or "Day" or "Hour" or "Minute" or "Second",
            "System.DateOnly" => property.Name is "Year" or "Month" or "Day",
            "System.TimeOnly" => property.Name is "Hour" or "Minute" or "Second",
            _ => false,
        };

        private AliasOperand? Conditional(ConditionalExpressionSyntax conditional, Dictionary<string, IntRange> bounds)
        {
            if (Condition(conditional.Condition, bounds) is not { } test)
                return null;
            var trueBounds = NarrowTrue(conditional.Condition, bounds);
            var falseBounds = NarrowFalse(conditional.Condition, bounds);

            var resultType = model.GetTypeInfo(conditional, ct).Type;
            var isBool = resultType?.SpecialType == SpecialType.System_Boolean;
            string? whenTrueText;
            string? whenFalseText;
            bool hasInput;
            IntRange? range = null;

            if (isBool)
            {
                whenTrueText = BoolBranch(conditional.WhenTrue, trueBounds, out var tInput);
                if (whenTrueText is null)
                    return null;
                whenFalseText = BoolBranch(conditional.WhenFalse, falseBounds, out var fInput);
                if (whenFalseText is null)
                    return null;
                hasInput = true; // test already has an input (Condition refuses constants)
                _ = tInput;
                _ = fInput;
            }
            else
            {
                if (Value(conditional.WhenTrue, trueBounds) is not { } tVal || Value(conditional.WhenFalse, falseBounds) is not { } fVal)
                    return null;
                whenTrueText = tVal.Text;
                whenFalseText = fVal.Text;
                hasInput = true;
                var tr = tVal.Range ?? IntRange.FromType(tVal.Type);
                var fr = fVal.Range ?? IntRange.FromType(fVal.Type);
                if (tr is not null && fr is not null)
                    range = IntRange.Union(tr.Value, fr.Value);
            }

            return new AliasOperand(hasInput, "(" + test + " ? " + whenTrueText + " : " + whenFalseText + ")", resultType, false, "?:", range);
        }

        private string? BoolBranch(ExpressionSyntax branch, Dictionary<string, IntRange> bounds, out bool hasInput)
        {
            hasInput = false;
            if (branch is LiteralExpressionSyntax lit && (lit.IsKind(SyntaxKind.TrueLiteralExpression) || lit.IsKind(SyntaxKind.FalseLiteralExpression)))
                return lit.Token.Text;
            if (Condition(branch, bounds) is { } cond)
            {
                hasInput = true;
                return cond;
            }
            return null;
        }

        private AliasOperand? Coalesce(BinaryExpressionSyntax coalesce, Dictionary<string, IntRange> bounds)
        {
            if (Value(coalesce.Left, bounds) is not { } left || Value(coalesce.Right, bounds) is not { } right)
                return null;
            var resultType = model.GetTypeInfo(coalesce, ct).Type ?? right.Type ?? left.Type;
            IntRange? range = null;
            var lr = left.Range ?? IntRange.FromType(left.Type);
            var rr = right.Range ?? IntRange.FromType(right.Type);
            if (lr is not null && rr is not null)
                range = IntRange.Union(lr.Value, rr.Value);
            return new AliasOperand(left.HasInput || right.HasInput, "(" + left.Text + " ?? " + right.Text + ")", resultType, false, "??", range);
        }

        private AliasOperand? WideningCast(CastExpressionSyntax cast, Dictionary<string, IntRange> bounds)
        {
            var targetType = model.GetTypeInfo(cast.Type, ct).Type;
            if (Value(cast.Expression, bounds) is not { } inner)
                return null;
            if (targetType is null || inner.Type is null || !IsAllowedWideningCast(inner.Type, targetType))
                return FailOperand(Diagnostics.AliasConstruct, cast.GetLocation(), "(T)");
            var targetDisplay = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var range = Underlying(targetType).SpecialType == SpecialType.System_Int32 ? (inner.Range ?? IntRange.FromType(inner.Type)) : null;
            return new AliasOperand(inner.HasInput, "((" + targetDisplay + ")" + inner.Text + ")", targetType, false, "(T)", range);
        }

        private static bool IsAllowedWideningCast(ITypeSymbol from, ITypeSymbol to)
        {
            var fu = Underlying(from);
            var tu = Underlying(to);
            // Nullable lift of the same type (e.g. (int?)x, (decimal?)x)
            if (SymbolEqualityComparer.Default.Equals(fu, tu))
                return true;
            // Small integer -> int
            if (tu.SpecialType == SpecialType.System_Int32 && fu.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16)
                return true;
            // Integer -> decimal
            if (tu.SpecialType == SpecialType.System_Decimal && fu.SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32)
                return true;
            return false;
        }

        private AliasOperand? Member(ExpressionSyntax expression, Dictionary<string, IntRange> bounds)
        {
            var name = expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : ((IdentifierNameSyntax)expression).Identifier.ValueText;
            var symbol = model.GetSymbolInfo(expression, ct).Symbol;
            // A const or an enum member is written fully qualified: the user's using directives do not reach the generated file.
            if (symbol is IFieldSymbol { IsConst: true } constant)
            {
                var range = constant.HasConstantValue && constant.ConstantValue is { } val ? TryNumericConstant(val) : null;
                return new AliasOperand(false, constant.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + SetterCalls.Identifier(constant.Name),
                    constant.Type, false, name, range);
            }
            if (expression is MemberAccessExpressionSyntax count && symbol is IPropertySymbol { Name: "Count", IsStatic: false } countMember
                && CollectionElement(countMember.ContainingType) is not null && CollectionInput(count.Expression) is { } collection)
                return CollectionOperand(collection, countMember.Type, "Count", null);
            if (expression is MemberAccessExpressionSyntax receiver && symbol is IPropertySymbol { IsStatic: false } member
                && (IsDatePart(member) || member is { Name: "Length", ContainingType.SpecialType: SpecialType.System_String }
                    && IsNonNullReceiver(receiver.Expression)))
            {
                if (Value(receiver.Expression, bounds) is not { } operand)
                    return null;
                return new AliasOperand(operand.HasInput, "(" + operand.Text + ")." + member.Name, member.Type, false, member.Name,
                    member.Type.SpecialType == SpecialType.System_Int32 ? new IntRange(0, int.MaxValue) : null);
            }
            var throughThis = expression is IdentifierNameSyntax || expression is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax };
            if (symbol is IPropertySymbol { IsStatic: false } property && throughThis)
                return Input(property, expression, bounds);
            Fail(Diagnostics.AliasForeignMember, expression.GetLocation(), name);
            return null;
        }

        private AliasOperand? Input(IPropertySymbol property, ExpressionSyntax at, Dictionary<string, IntRange> bounds)
        {
            var declared = property.PartialDefinitionPart ?? property;
            var location = at.GetLocation();
            if (!SymbolEqualityComparer.Default.Equals(declared.ContainingType, owner) && !IsPersistentAncestor(owner, declared.ContainingType))
                return FailOperand(Diagnostics.AliasInputNotStored, location, declared.Name);
            if (IsAlias(declared))
                return ExpandNestedAlias(declared, location, bounds);
            if (NavigationAttribute(declared, AssociationAttribute) is not null || NavigationAttribute(declared, KeyOfAttribute) is not null)
                return FailOperand(Diagnostics.AliasInputReference, location, declared.Name);
            if (NavigationAttribute(declared, FieldAttribute) is null)
                return FailOperand(Diagnostics.AliasInputNotStored, location, declared.Name);
            if (IsDelayed(declared))
                return FailOperand(Diagnostics.AliasInputDelayed, location, declared.Name);
            if (ProtectionOf(declared) is not null)
                return FailOperand(Diagnostics.AliasInputProtected, location, declared.Name);
            if (ValueTypeSymbolOf(declared.Type) is not null || !TryMapType(declared.Type, out _, out _, out _, out _))
                return FailOperand(Diagnostics.AliasInputType, location, declared.Name, declared.Type.ToDisplayString());
            if (!Inputs.Contains(declared.Name))
                Inputs.Add(declared.Name);
            var range = bounds.TryGetValue(declared.Name, out var narrowed) ? narrowed : IntRange.FromType(declared.Type);
            return new AliasOperand(true, AliasParameter + "." + SetterCalls.Identifier(declared.Name), declared.Type, false, declared.Name, range);
        }

        private AliasOperand? ExpandNestedAlias(IPropertySymbol target, Location at, Dictionary<string, IntRange> bounds)
        {
            if (!visiting.Add(target.Name))
                return FailOperand(Diagnostics.AliasOverAlias, at, target.Name);
            try
            {
                var decl = target.DeclaringSyntaxReferences.Length == 1 ? target.DeclaringSyntaxReferences[0].GetSyntax(ct) as PropertyDeclarationSyntax : null;
                if (decl?.ExpressionBody is not { } body)
                    return FailOperand(Diagnostics.AliasShape, at, target.Name);
                var targetModel = model.SyntaxTree == body.SyntaxTree ? model : model.Compilation.GetSemanticModel(body.SyntaxTree);
                var nested = new AliasReader(targetModel, owner, displayName, aliasName, ct);
                foreach (var v in visiting)
                    nested.visiting.Add(v);
                if (body.Expression.DescendantNodesAndSelf().OfType<CheckedExpressionSyntax>().FirstOrDefault() is { } context)
                {
                    Fail(Diagnostics.AliasChecked, context.Keyword.GetLocation(), context.Keyword.Text);
                    return null;
                }
                AliasOperand? result;
                if (target.Type.SpecialType == SpecialType.System_Boolean)
                {
                    var condText = nested.Condition(body.Expression, bounds);
                    result = condText is null ? null : new AliasOperand(true, "(" + condText + ")", target.Type, false, target.Name, null);
                }
                else
                {
                    var val = nested.Value(body.Expression, bounds);
                    result = val is null ? null : val.Value with { Text = "(" + val.Value.Text + ")", Name = target.Name };
                }
                if (nested.Error is { } err)
                {
                    Error ??= err;
                    return null;
                }
                foreach (var input in nested.Inputs)
                    if (!Inputs.Contains(input))
                        Inputs.Add(input);
                return result;
            }
            finally
            {
                visiting.Remove(target.Name);
            }
        }

        // Interval narrowing from simple conjunctions like `Quantity >= 0 && Quantity <= 1000`.
        private Dictionary<string, IntRange> NarrowTrue(ExpressionSyntax condition, Dictionary<string, IntRange> current)
        {
            while (condition is ParenthesizedExpressionSyntax p)
                condition = p.Expression;
            if (condition is BinaryExpressionSyntax and && and.IsKind(SyntaxKind.LogicalAndExpression))
                return NarrowTrue(and.Right, NarrowTrue(and.Left, current));
            if (condition is BinaryExpressionSyntax cmp && IsComparison(cmp) && TryExtractBound(cmp, negate: false, out var propName, out var bound))
                return IntersectBound(current, propName, bound);
            return current;
        }

        private Dictionary<string, IntRange> NarrowFalse(ExpressionSyntax condition, Dictionary<string, IntRange> current)
        {
            while (condition is ParenthesizedExpressionSyntax p)
                condition = p.Expression;
            if (condition is BinaryExpressionSyntax cmp && IsComparison(cmp) && TryExtractBound(cmp, negate: true, out var propName, out var bound))
                return IntersectBound(current, propName, bound);
            return current;
        }

        private static Dictionary<string, IntRange> IntersectBound(Dictionary<string, IntRange> current, string name, IntRange bound)
        {
            var next = new Dictionary<string, IntRange>(current, StringComparer.Ordinal);
            next[name] = next.TryGetValue(name, out var existing) ? IntRange.Intersect(existing, bound) : bound;
            return next;
        }

        private bool TryExtractBound(BinaryExpressionSyntax cmp, bool negate, out string propName, out IntRange bound)
        {
            propName = "";
            bound = default;
            if (TrySimpleIntProperty(cmp.Left, out var leftProp, out var leftType) && TryEvalIntConstant(cmp.Right, out var rightConst))
                return ApplyBound(leftProp, leftType, cmp.Kind(), rightConst, negate, flip: false, out propName, out bound);
            if (TrySimpleIntProperty(cmp.Right, out var rightProp, out var rightType) && TryEvalIntConstant(cmp.Left, out var leftConst))
                return ApplyBound(rightProp, rightType, cmp.Kind(), leftConst, negate, flip: true, out propName, out bound);
            return false;
        }

        private static bool ApplyBound(string name, ITypeSymbol type, SyntaxKind kind, decimal k, bool negate, bool flip, out string propName, out IntRange bound)
        {
            propName = name;
            bound = default;
            var baseRange = IntRange.FromType(type);
            if (baseRange is null)
                return false;
            var op = kind;
            if (flip)
                op = op switch
                {
                    SyntaxKind.LessThanExpression => SyntaxKind.GreaterThanExpression,
                    SyntaxKind.LessThanOrEqualExpression => SyntaxKind.GreaterThanOrEqualExpression,
                    SyntaxKind.GreaterThanExpression => SyntaxKind.LessThanExpression,
                    SyntaxKind.GreaterThanOrEqualExpression => SyntaxKind.LessThanOrEqualExpression,
                    _ => op,
                };
            if (negate)
                op = op switch
                {
                    SyntaxKind.LessThanExpression => SyntaxKind.GreaterThanOrEqualExpression,
                    SyntaxKind.LessThanOrEqualExpression => SyntaxKind.GreaterThanExpression,
                    SyntaxKind.GreaterThanExpression => SyntaxKind.LessThanOrEqualExpression,
                    SyntaxKind.GreaterThanOrEqualExpression => SyntaxKind.LessThanExpression,
                    SyntaxKind.EqualsExpression => SyntaxKind.NotEqualsExpression,
                    SyntaxKind.NotEqualsExpression => SyntaxKind.EqualsExpression,
                    _ => op,
                };
            bound = op switch
            {
                SyntaxKind.GreaterThanOrEqualExpression => IntRange.Intersect(baseRange.Value, new(k, baseRange.Value.Max)),
                SyntaxKind.GreaterThanExpression => IntRange.Intersect(baseRange.Value, new(k + 1, baseRange.Value.Max)),
                SyntaxKind.LessThanOrEqualExpression => IntRange.Intersect(baseRange.Value, new(baseRange.Value.Min, k)),
                SyntaxKind.LessThanExpression => IntRange.Intersect(baseRange.Value, new(baseRange.Value.Min, k - 1)),
                SyntaxKind.EqualsExpression => new(k, k),
                _ => baseRange.Value,
            };
            return op is SyntaxKind.GreaterThanOrEqualExpression or SyntaxKind.GreaterThanExpression
                or SyntaxKind.LessThanOrEqualExpression or SyntaxKind.LessThanExpression or SyntaxKind.EqualsExpression;
        }

        private bool TrySimpleIntProperty(ExpressionSyntax expr, out string name, out ITypeSymbol type)
        {
            name = "";
            type = null!;
            while (expr is ParenthesizedExpressionSyntax p)
                expr = p.Expression;
            if (expr is not (IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }))
                return false;
            if (model.GetSymbolInfo(expr, ct).Symbol is not IPropertySymbol { IsStatic: false } prop)
                return false;
            var declared = prop.PartialDefinitionPart ?? prop;
            if (NavigationAttribute(declared, FieldAttribute) is null || !IsIntegerType(declared.Type))
                return false;
            name = declared.Name;
            type = declared.Type;
            return true;
        }

        private bool TryEvalIntConstant(ExpressionSyntax expr, out decimal value)
        {
            value = 0;
            if (model.GetConstantValue(expr, ct) is { HasValue: true, Value: { } v } && TryNumericConstant(v) is { } r)
            {
                value = r.Min;
                return true;
            }
            return false;
        }

        private static IntRange? TryNumericConstant(object val) => val switch
        {
            byte b => IntRange.Point(b),
            sbyte sb => IntRange.Point(sb),
            short s => IntRange.Point(s),
            ushort us => IntRange.Point(us),
            int i => IntRange.Point(i),
            _ => null,
        };

        private static bool IsIntegerType(ITypeSymbol type) =>
            Underlying(type).SpecialType is SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32;

        private static bool IsPersistentAncestor(INamedTypeSymbol type, INamedTypeSymbol candidate)
        {
            for (var parent = ChainParentOf(type); parent is not null; parent = ChainParentOf(parent))
                if (SymbolEqualityComparer.Default.Equals(parent, candidate))
                    return true;
            return false;
        }

        private AliasOperand? FailOperand(DiagnosticDescriptor descriptor, Location location, params string[] details)
        {
            Fail(descriptor, location, details);
            return null;
        }

        private string? Fail(DiagnosticDescriptor descriptor, Location location, params string[] details)
        {
            Error ??= new DiagnosticInfo(descriptor, LocationInfo.From(location), Args([displayName, aliasName, .. details]));
            return null;
        }

        private static bool IsComparison(ExpressionSyntax expression) =>
            expression.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or SyntaxKind.LessThanExpression
                or SyntaxKind.LessThanOrEqualExpression or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression;

        private static bool IsCondition(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
                expression = parenthesized.Expression;
            return IsComparison(expression) || expression.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.LogicalNotExpression;
        }

        private static ITypeSymbol Underlying(ITypeSymbol type) =>
            type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

        private static string CallName(InvocationExpressionSyntax invocation) => invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => "()",
        };

        // The construct as C# writes it, never a value from the body: messages are shown in four languages, so they name syntax, not words.
        private static string ConstructOf(ExpressionSyntax expression) => expression switch
        {
            BinaryExpressionSyntax binary => binary.OperatorToken.Text,
            PrefixUnaryExpressionSyntax prefix => prefix.OperatorToken.Text,
            PostfixUnaryExpressionSyntax postfix => postfix.OperatorToken.Text,
            AssignmentExpressionSyntax assignment => assignment.OperatorToken.Text,
            ConditionalExpressionSyntax => "?:",
            ConditionalAccessExpressionSyntax => "?.",
            IsPatternExpressionSyntax => "is",
            CastExpressionSyntax => "(T)",
            SwitchExpressionSyntax => "switch",
            WithExpressionSyntax => "with",
            BaseObjectCreationExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or AnonymousObjectCreationExpressionSyntax => "new",
            LambdaExpressionSyntax => "=>",
            AnonymousMethodExpressionSyntax => "delegate",
            ElementAccessExpressionSyntax or ElementBindingExpressionSyntax => "[]",
            InterpolatedStringExpressionSyntax => "$\"\"",
            TypeOfExpressionSyntax => "typeof",
            SizeOfExpressionSyntax => "sizeof",
            ThrowExpressionSyntax => "throw",
            AwaitExpressionSyntax => "await",
            TupleExpressionSyntax => "(,)",
            CollectionExpressionSyntax => "[]",
            MemberAccessExpressionSyntax pointer => pointer.OperatorToken.Text,
            _ => expression.Kind().ToString(),
        };
    }
}
