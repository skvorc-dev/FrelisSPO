using System.Globalization;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Reads the JSON tree form of a filter (card P1.F18.5, D-91) with the .NET JSON reader, a token at a time, with the validation and
/// literal typing of the text grammar (<see cref="FilterNodes"/>, <see cref="LiteralTyping"/>).
/// </summary>
/// <remarks>
/// <code>
/// condition: { "field": "Total", "op": "gt", "value": 100 }      op: eq ne gt ge lt le contains startswith endswith in
///            { "field": "Code",  "op": "in", "value": ["…", "…"] }
/// group:     { "logic": "and", "filters": [ … ] }                 logic: and or (one or more filters, grouped to the left), not (exactly one)
/// context:   { "field": "CreatedBy", "op": "eq", "context": "UserId" }      only with SpoFilterOptions.AllowContextValues
///            { "field": "Rank", "op": "le", "context": "Item", "key": "limit" }
///            { "field": "Code", "op": "in", "context": "ActiveCompanyIds" }
///            { "context": "Roles", "op": "contains", "value": "Admin" }     { "context": "UserId", "op": "eq", "value": null }
/// columns:   { "field": "Rank", "op": "lt", "column": "Limit" }     two fields of the row (card P1.F18.1)
/// subtype:   { "is": "CreditNote" }   { "is": "CreditNote", "filter": { … } }   a class from SpoFilterOptions.Subtypes (card P1.F18.25)
/// </code>
/// Property and operator names are exact (lower case); properties may come in any order; a duplicate or unknown property, a comment and
/// a trailing comma are refused. Values: a JSON string for text, a <see cref="Guid"/>, a time, an enum member name, a decimal or 64-bit
/// integer (also as a number) and Base64 bytes; a JSON number for the other numbers; <c>true</c>/<c>false</c>; <c>null</c> with
/// <c>eq</c>/<c>ne</c>. A context value is written by its name, never by its current value (D-164); a reader for input from outside
/// refuses it. Positions are UTF-8 byte offsets. A constant is <c>{ "constant": true }</c> (a lambda's <c>x.Rank &gt; null</c> is false).
/// <para>
/// The versioned envelope (card P1.F18.5b) wraps this tree: <c>{ "version": 1, "filter": { … } }</c>, written by
/// <see cref="FilterJsonWriter"/>. A root object whose first member is <c>version</c> is read as the envelope: the version is read
/// before the tree, a newer one than <see cref="FilterJsonWriter.Version"/> is SPO1238, and a field the entity no longer has as a usable stored
/// field is SPO1238 naming the field (a stored filter is the application's data). Every other refusal stays SPO1230.
/// </para>
/// </remarks>
internal sealed class FilterJsonReader
{
    private readonly Type entity;
    private readonly SpoFilterOptions options;
    private readonly bool stored;
    private int terms;

    private FilterJsonReader(Type entity, SpoFilterOptions options, bool stored)
    {
        this.entity = entity;
        this.options = options;
        this.stored = stored;
    }

    private readonly record struct Scalar(JsonTokenType Type, string? Text, int Position);

    private sealed record Value(Scalar? Single, List<Scalar>? Items, int Position);

    /// <summary>Reads <paramref name="json"/> into a filter over <paramref name="entity"/>.</summary>
    public static SpoFilter Read(Type entity, string json, SpoFilterOptions options)
    {
        // The input is in memory already: its size is checked before any of it is read.
        if (Encoding.UTF8.GetByteCount(json) > options.MaxInputLength)
            throw new SpoFilterSyntaxException(options.MaxInputLength, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.InputTooLong);
        var utf8 = Encoding.UTF8.GetBytes(json);
        // The bytes hold another character in the place of a lone surrogate of the string, so both forms are asked (SPO1317).
        if (Data.UnicodeText.HasLoneSurrogate(json) || Data.UnicodeText.HasLoneSurrogateInJson(utf8))
            throw Data.SpoValueException.TextNotUnicode(entity.Name, "?");
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions
        {
            // Each group is an object and an array, the envelope one more object; the group count is checked first, so the reader's
            // limit is only a backstop.
            MaxDepth = (options.MaxDepth * 2) + 3,
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        });
        if (!Advance(ref reader))
            throw new SpoFilterSyntaxException(0, SpoFilterTokenKind.End, SpoFilterSyntaxError.Empty);
        if (reader.TokenType != JsonTokenType.StartObject)
            throw Unexpected(ref reader);
        var version = EnvelopeVersion(reader);
        var root = version is null
            ? new FilterJsonReader(entity, options, stored: false).Node(ref reader, 1)
            : new FilterJsonReader(entity, options, stored: true).Envelope(ref reader);
        if (Advance(ref reader))
            throw Unexpected(ref reader);
        return new SpoFilter(entity, root);
    }

    // The version of an envelope: its first member, read on a copy of the reader before the tree, so a newer form, which may have nodes
    // this reader does not know, is refused before any of them is read. Null when the first member is another (the bare tree). Only the
    // first member is looked at, so the limits are still enforced while the rest is read.
    private static int? EnvelopeVersion(Utf8JsonReader probe)
    {
        if (!Advance(ref probe) || probe.TokenType != JsonTokenType.PropertyName || !probe.ValueTextEquals("version"u8))
            return null;
        Advance(ref probe);
        if (probe.TokenType != JsonTokenType.Number || !probe.TryGetInt32(out var version) || version < 1)
            throw new SpoFilterSyntaxException((int)probe.TokenStartIndex, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
        if (version > FilterJsonWriter.Version)
            throw new SpoStoredFilterException(version, FilterJsonWriter.Version);
        return version;
    }

    private SpoFilterNode Envelope(ref Utf8JsonReader reader)
    {
        var start = (int)reader.TokenStartIndex;
        var seenVersion = false;
        SpoFilterNode? filter = null;
        while (true)
        {
            Advance(ref reader);
            if (reader.TokenType == JsonTokenType.EndObject)
                break;
            var at = (int)reader.TokenStartIndex;
            if (reader.ValueTextEquals("version"u8))
            {
                if (seenVersion)
                    throw new SpoFilterSyntaxException(at, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.DuplicateMember);
                seenVersion = true;
                Advance(ref reader); // checked before the tree was read
            }
            else if (reader.ValueTextEquals("filter"u8))
            {
                filter = Once(filter, at);
                Advance(ref reader);
                if (reader.TokenType != JsonTokenType.StartObject)
                    throw Unexpected(ref reader);
                filter = Node(ref reader, 1);
            }
            else
                throw new SpoFilterSyntaxException(at, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.UnknownMember);
        }
        // Version 1 is the only form; a later version adds its reading here.
        return filter ?? throw Missing(start);
    }

    private SpoFilterNode Node(ref Utf8JsonReader reader, int depth)
    {
        var start = (int)reader.TokenStartIndex;
        if (depth > options.MaxDepth)
            throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooDeep);
        Scalar? logic = null, field = null, op = null, context = null, key = null;
        Scalar? constant = null, column = null, collection = null, quantifier = null, alias = null, subtype = null;
        Utf8JsonReader inner = default; // a copy of the reader at the nested filter, read once the collection (and so the child's class) is known
        var hasInner = false;
        (ScalarOperand Left, ScalarOperand Right)? scalar = null;
        Value? value = null;
        List<SpoFilterNode>? filters = null;
        while (true)
        {
            Advance(ref reader);
            if (reader.TokenType == JsonTokenType.EndObject)
                break;
            var at = (int)reader.TokenStartIndex;
            if (reader.ValueTextEquals("logic"u8))
                logic = Once(logic, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("field"u8))
                field = Once(field, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("op"u8))
                op = Once(op, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("context"u8))
            {
                if (!options.AllowContextValues)
                    throw new SpoFilterSyntaxException(at, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.ContextValueRefused);
                context = Once(context, at) ?? Text(ref reader);
            }
            else if (reader.ValueTextEquals("key"u8))
                key = Once(key, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("value"u8))
                value = Once(value, at) ?? ReadValue(ref reader);
            else if (reader.ValueTextEquals("filters"u8))
                filters = Once(filters, at) ?? Children(ref reader, depth);
            else if (reader.ValueTextEquals("scalar"u8))
            {
                if (scalar is not null)
                    throw new SpoFilterSyntaxException(at, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.DuplicateMember);
                Advance(ref reader);
                if (reader.TokenType != JsonTokenType.StartArray)
                    throw Unexpected(ref reader);
                var left = ReadScalarOperand(ref reader, depth + 1);
                var right = ReadScalarOperand(ref reader, depth + 1);
                Advance(ref reader);
                if (reader.TokenType != JsonTokenType.EndArray)
                    throw Unexpected(ref reader);
                scalar = (left, right);
            }
            else if (reader.ValueTextEquals("column"u8))
                column = Once(column, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("collection"u8))
                collection = Once(collection, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("quantifier"u8))
                quantifier = Once(quantifier, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("filter"u8))
            {
                if (hasInner)
                    throw new SpoFilterSyntaxException(at, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.DuplicateMember);
                Advance(ref reader);
                if (reader.TokenType != JsonTokenType.StartObject)
                    throw Unexpected(ref reader);
                inner = reader;
                hasInner = true;
                try
                {
                    reader.Skip();
                }
                catch (JsonException)
                {
                    throw new SpoFilterSyntaxException((int)reader.BytesConsumed, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.InvalidJson);
                }
            }
            else if (reader.ValueTextEquals("alias"u8))
                alias = Once(alias, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("is"u8))
                subtype = Once(subtype, at) ?? Text(ref reader);
            else if (reader.ValueTextEquals("constant"u8))
                constant = Once(constant, at) ?? Flag(ref reader);
            else
                throw new SpoFilterSyntaxException(at, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.UnknownMember);
        }

        if (scalar is { } operands)
        {
            if (op is not { } scalarOperator || logic is not null || field is not null || context is not null || key is not null
                || constant is not null || column is not null || collection is not null || quantifier is not null || alias is not null
                || subtype is not null || hasInner || value is not null || filters is not null)
                throw Missing(start);
            if (++terms > options.MaxTerms)
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooManyTerms);
            if (!ComputedOperand(operands.Left.Expression) && !ComputedOperand(operands.Right.Expression))
                throw Missing(start);
            var comparison = FilterNodes.Operator(scalarOperator.Text) ?? throw new SpoFilterSyntaxException(
                scalarOperator.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator);
            if (HasInferredResult(operands.Left.Expression) || HasInferredResult(operands.Right.Expression))
            {
                if (!RegisteredOperand(operands.Left.Expression) && !RegisteredOperand(operands.Right.Expression))
                    throw Missing(start);
                return new SpoFilterScalarComparison(DeferredScalar(operands.Left), comparison, DeferredScalar(operands.Right));
            }
            var type = (operands.Left.Expression ?? operands.Right.Expression)!.StorageType;
            var left = operands.Left.Expression ?? ScalarLiteral(operands.Left.Literal!.Value, type);
            var right = operands.Right.Expression ?? ScalarLiteral(operands.Right.Literal!.Value, type);
            if (left.StorageType != right.StorageType)
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.OperatorNotAllowed);
            return new SpoFilterScalarComparison(left, comparison, right);
        }

        if (subtype is { } subtypeName)
        {
            // A subtype condition (card P1.F18.25): { "is": "CreditNote" } or { "is": "CreditNote", "filter": { … } }, nothing else in the object.
            if (collection is not null || logic is not null || field is not null || op is not null || context is not null || key is not null || value is not null
                || filters is not null || column is not null || constant is not null || quantifier is not null || alias is not null)
                throw Missing(start);
            if (++terms > options.MaxTerms)
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooManyTerms);
            return SubtypeNode(subtypeName, hasInner, ref inner, depth);
        }
        if (collection is { } children)
        {
            // A condition over children (card P1.F18.11): { "collection": "Lines", "quantifier": "any" | "all" | "count", "filter": { … } }
            if (logic is not null || context is not null || key is not null || column is not null || constant is not null || filters is not null
                || quantifier is null)
                throw Missing(start);
            if (++terms > options.MaxTerms)
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooManyTerms);
            return CollectionNode(children, quantifier.Value, field, op, value, hasInner, ref inner, depth, start);
        }
        if (hasInner || quantifier is not null)
            throw Missing(start);
        if (alias is { } aliasName)
        {
            // Card P1.F5e.5: { "alias": "IsOpenUnpaid" } is a boolean alias property used as a condition, alone in its object.
            if (logic is not null || field is not null || op is not null || context is not null || key is not null || value is not null || filters is not null || column is not null
                || constant is not null)
                throw Missing(start);
            if (++terms > options.MaxTerms)
                throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooManyTerms);
            if (!FilterFields.IsAlias(entity, aliasName.Text!))
                throw stored ? new SpoStoredFilterException(aliasName.Text!, entity.Name)
                    : new SpoFilterSyntaxException(aliasName.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownName);
            return new SpoFilterAlias(aliasName.Text!);
        }
        if (constant is { } flag)
            return logic is null && field is null && op is null && context is null && key is null && value is null && filters is null && column is null
                ? (flag.Type == JsonTokenType.True ? SpoFilterConstant.TrueNode : SpoFilterConstant.FalseNode)
                : throw Missing(start);
        if (logic is { } group)
            return field is null && op is null && context is null && key is null && value is null && column is null && filters is { Count: > 0 }
                ? Group(group, filters, start)
                : throw Missing(start);
        if (filters is not null || op is null)
            throw Missing(start);
        if (++terms > options.MaxTerms)
            throw new SpoFilterSyntaxException(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooManyTerms);
        if (column is { } other)
            return field is { } first && context is null && key is null && value is null
                ? Columns(Resolve(first), op.Value, Resolve(other))
                : throw Missing(start);
        if (context is { } named)
            return Context(field, op.Value, named, key, value, start);
        if (field is null || key is not null)
            throw Missing(start);
        return Condition(Resolve(field.Value), op.Value, value, start, options.RefuseEmptyLists);
    }

    internal static SpoValueExpression ReadComputed(Type entity, string json, SpoFilterOptions options)
    {
        if (Encoding.UTF8.GetByteCount(json) > options.MaxInputLength)
            throw new SpoFilterSyntaxException(options.MaxInputLength, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.InputTooLong);
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { MaxDepth = options.MaxDepth * 2 + 1 });
        var parsed = new FilterJsonReader(entity, options, stored: false).ReadScalarOperand(ref reader, 1).Expression;
        if (!ComputedOperand(parsed) || Advance(ref reader))
            throw Unexpected(ref reader);
        return parsed!;
    }

    private static bool ComputedOperand(SpoValueExpression? value) =>
        value is SpoFunctionValueExpression or SpoArithmeticValueExpression || RegisteredOperand(value);

    private static bool RegisteredOperand(SpoValueExpression? value) => value is SpoRegisteredFunctionOperand
        or SpoCollectionValueExpression { Kind: SpoCollectionKind.Registered };

    private static bool HasInferredResult(SpoValueExpression? value) => value is SpoRegisteredFunctionOperand { DeclaredType: null }
        or SpoCollectionValueExpression { RegisteredAggregate: { DeclaredType: null } } or DeferredFilterOperand;

    private readonly record struct ScalarOperand(SpoValueExpression? Expression, Scalar? Literal = null);

    private ScalarOperand ReadScalarOperand(ref Utf8JsonReader reader, int depth, int functionDepth = 0)
    {
        Advance(ref reader);
        var position = (int)reader.TokenStartIndex;
        if (depth > options.MaxDepth)
            throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooDeep);
        if (reader.TokenType != JsonTokenType.StartObject)
            throw Unexpected(ref reader);
        Advance(ref reader);
        if (reader.TokenType != JsonTokenType.PropertyName)
            throw Unexpected(ref reader);
        ScalarOperand operand;
        if (reader.ValueTextEquals("field"u8))
        {
            var field = Resolve(Text(ref reader));
            if (field.IsReference || field.Type.IsEnum)
                throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.NotFilterable);
            operand = new ScalarOperand(new SpoColumnValueExpression(field.Name, QueryTranslator.StorageTypeOf(field.Type)));
        }
        else if (reader.ValueTextEquals("value"u8))
        {
            Advance(ref reader);
            operand = new ScalarOperand(null, ReadScalar(ref reader));
        }
        else if (reader.ValueTextEquals("registered"u8))
        {
            operand = new ScalarOperand(ReadRegisteredFunction(ref reader, depth, functionDepth));
        }
        else if (reader.ValueTextEquals("registeredAggregate"u8))
        {
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.StartArray)
                throw Unexpected(ref reader);
            var name = Text(ref reader);
            var (collection, child) = FilterFields.ResolveCollection(entity, name.Text!, name.Position);
            var childReader = new FilterJsonReader(child, options, stored);
            var function = childReader.ReadScalarOperand(ref reader, depth + 1, functionDepth + 1).Expression as SpoRegisteredFunctionOperand
                ?? throw Unexpected(ref reader);
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.EndArray)
                throw Unexpected(ref reader);
            operand = new ScalarOperand(new SpoCollectionValueExpression(collection, SpoCollectionKind.Registered, null, function.StorageType)
            {
                RegisteredAggregate = function,
            });
        }
        else if (reader.ValueTextEquals("untyped"u8))
        {
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.StartArray)
                throw Unexpected(ref reader);
            var kind = Text(ref reader);
            var value = Text(ref reader);
            if (!Enum.TryParse<SpoFilterTokenKind>(kind.Text, out var token) || token.ToString() != kind.Text
                || value.Text is not { } raw || !FilterParser.IsValidDeferredOperand(token, raw))
                throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.InvalidLiteral);
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.EndArray)
                throw Unexpected(ref reader);
            operand = new ScalarOperand(new DeferredFilterOperand(token, raw));
        }
        else if (reader.ValueTextEquals("typed"u8))
        {
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.StartArray)
                throw Unexpected(ref reader);
            var type = ReadStorageType(ref reader);
            Advance(ref reader);
            operand = new ScalarOperand(ScalarLiteral(ReadScalar(ref reader), type));
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.EndArray)
                throw Unexpected(ref reader);
        }
        else if (reader.ValueTextEquals("decimal"u8) || reader.ValueTextEquals("double"u8) || reader.ValueTextEquals("long"u8))
        {
            var type = reader.ValueTextEquals("decimal"u8) ? SpoStorageType.Decimal
                : reader.ValueTextEquals("double"u8) ? SpoStorageType.Double : SpoStorageType.Int64;
            Advance(ref reader);
            operand = new ScalarOperand(ScalarLiteral(ReadScalar(ref reader), type));
        }
        else if (ScalarFunctions.TryParseArithmetic(reader.GetString(), out var arithmetic))
        {
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.StartArray)
                throw Unexpected(ref reader);
            var leftOperand = ReadScalarOperand(ref reader, depth + 1);
            var rightOperand = ReadScalarOperand(ref reader, depth + 1);
            Advance(ref reader);
            if (reader.TokenType != JsonTokenType.EndArray)
                throw Unexpected(ref reader);
            var type = (leftOperand.Expression ?? rightOperand.Expression)?.StorageType;
            if (type is not { } numericType || !ScalarFunctions.IsNumeric(numericType))
                throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.OperatorNotAllowed);
            var left = leftOperand.Expression ?? ScalarLiteral(leftOperand.Literal!.Value, numericType);
            var right = rightOperand.Expression ?? ScalarLiteral(rightOperand.Literal!.Value, numericType);
            if (ScalarFunctions.Promote(left.StorageType, right.StorageType) is not { } resultType)
                throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.OperatorNotAllowed);
            operand = new ScalarOperand(new SpoArithmeticValueExpression(arithmetic, left, right, resultType) { CheckStorage = true });
        }
        else
        {
            var name = reader.GetString();
            if (!ScalarFunctions.TryParse(name, out var function))
                throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.UnknownMember);
            if (functionDepth == ScalarFunctions.MaxChainLength)
                throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooDeep);
            var inner = ReadScalarOperand(ref reader, depth + 1, functionDepth + 1).Expression;
            if (inner is null || ScalarFunctions.ResultType(function, inner.StorageType) is not { } resultType)
                throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.OperatorNotAllowed);
            operand = new ScalarOperand(new SpoFunctionValueExpression(function, inner, resultType));
        }
        Advance(ref reader);
        if (reader.TokenType != JsonTokenType.EndObject)
            throw Unexpected(ref reader);
        return operand;
    }

    private SpoRegisteredFunctionOperand ReadRegisteredFunction(ref Utf8JsonReader reader, int depth, int functionDepth)
    {
        if (functionDepth >= ScalarFunctions.MaxChainLength)
            throw new SpoFilterSyntaxException((int)reader.TokenStartIndex, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.TooDeep);
        Advance(ref reader);
        if (reader.TokenType != JsonTokenType.StartArray)
            throw Unexpected(ref reader);

        var name = Text(ref reader);
        if (name.Text is not { } logical || !SpoQueryFunctionRegistration.IsLogicalName(logical))
            throw new SpoFilterSyntaxException(name.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
        var typeToken = reader;
        Advance(ref typeToken);
        SpoStorageType? result;
        if (typeToken.TokenType == JsonTokenType.Null)
        {
            result = null;
            reader = typeToken;
        }
        else
        {
            result = ReadStorageType(ref reader);
        }
        Advance(ref reader);
        if (reader.TokenType != JsonTokenType.StartArray)
            throw Unexpected(ref reader);

        var arguments = new List<SpoValueExpression>();
        while (true)
        {
            var next = reader;
            Advance(ref next);
            if (next.TokenType == JsonTokenType.EndArray)
            {
                reader = next;
                break;
            }
            if (arguments.Count >= options.MaxListItems)
                throw new SpoFilterSyntaxException((int)next.TokenStartIndex, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.ListTooLong);
            var argument = ReadScalarOperand(ref reader, depth + 1, functionDepth + 1).Expression;
            if (argument is not (SpoColumnValueExpression or SpoConstantValueExpression or DeferredFilterOperand))
                throw Unexpected(ref reader);
            arguments.Add(argument);
        }
        Advance(ref reader);
        if (reader.TokenType != JsonTokenType.EndArray)
            throw Unexpected(ref reader);
        return new SpoRegisteredFunctionOperand(logical, arguments.ToArray(), result);
    }

    private static SpoValueExpression DeferredScalar(ScalarOperand operand)
    {
        if (operand.Expression is { } expression)
            return expression;
        var literal = operand.Literal!.Value;
        return literal.Type switch
        {
            JsonTokenType.String => new DeferredFilterOperand(SpoFilterTokenKind.String, literal.Text!),
            JsonTokenType.Number => new DeferredFilterOperand(SpoFilterTokenKind.Number, literal.Text!),
            JsonTokenType.True => new DeferredFilterOperand(SpoFilterTokenKind.Keyword, "true"),
            JsonTokenType.False => new DeferredFilterOperand(SpoFilterTokenKind.Keyword, "false"),
            _ => new DeferredFilterOperand(SpoFilterTokenKind.Keyword, "null"),
        };
    }

    private SpoStorageType ReadStorageType(ref Utf8JsonReader reader)
    {
        var name = Text(ref reader);
        if (!Enum.TryParse<SpoStorageType>(name.Text, out var type) || !Enum.IsDefined(type) || type.ToString() != name.Text)
            throw new SpoFilterSyntaxException(name.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
        return type;
    }

    private static SpoConstantValueExpression ScalarLiteral(Scalar literal, SpoStorageType type)
    {
        object? value = (type, literal.Type) switch
        {
            (_, JsonTokenType.Null) => null,
            (SpoStorageType.String, JsonTokenType.String) => literal.Text,
            (SpoStorageType.Boolean, JsonTokenType.True or JsonTokenType.False) => literal.Type == JsonTokenType.True,
            (SpoStorageType.Int32, JsonTokenType.Number) when int.TryParse(literal.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
            (SpoStorageType.Int64, JsonTokenType.Number or JsonTokenType.String) when long.TryParse(literal.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) => whole,
            (SpoStorageType.Double, JsonTokenType.Number) when double.TryParse(literal.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
                && double.IsFinite(real) => real,
            (SpoStorageType.Decimal, JsonTokenType.String or JsonTokenType.Number) when decimal.TryParse(literal.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var money) => money,
            (SpoStorageType.Guid, JsonTokenType.String) when Guid.TryParseExact(literal.Text, "D", out var guid) => guid,
            (SpoStorageType.DateTime, JsonTokenType.String) when DateTime.TryParseExact(literal.Text, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) => time,
            (SpoStorageType.DateTimeOffset, JsonTokenType.String) when DateTimeOffset.TryParseExact(literal.Text, "yyyy-MM-dd'T'HH:mm:ss.fffffffzzz",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset) => offset,
            (SpoStorageType.DateOnly, JsonTokenType.String) when DateOnly.TryParseExact(literal.Text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day) => day,
            (SpoStorageType.TimeOnly, JsonTokenType.String) when TimeOnly.TryParseExact(literal.Text, "HH:mm:ss.fffffff", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var clock) => clock,
            (SpoStorageType.Binary, JsonTokenType.String) => ScalarBytes(literal),
            _ => throw new SpoFilterSyntaxException(literal.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral),
        };
        return new SpoConstantValueExpression(value, type);
    }

    private static byte[] ScalarBytes(Scalar literal)
    {
        try
        {
            return Convert.FromBase64String(literal.Text!);
        }
        catch (FormatException)
        {
            throw new SpoFilterSyntaxException(literal.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
        }
    }

    private SpoFilterNode CollectionNode(Scalar collection, Scalar quantifier, Scalar? field, Scalar? op, Value? value, bool hasInner, ref Utf8JsonReader inner, int depth, int start)
    {
        if (inSubtype)
            throw new SpoFilterSyntaxException(collection.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.FunctionCall);
        var (name, childType) = ResolveCollection(collection);
        var kind = quantifier.Text switch
        {
            "any" => SpoCollectionKind.Any,
            "all" => SpoCollectionKind.All,
            "count" => SpoCollectionKind.Count,
            "sum" => SpoCollectionKind.Sum,
            "min" => SpoCollectionKind.Min,
            "max" => SpoCollectionKind.Max,
            _ => throw new SpoFilterSyntaxException(quantifier.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator),
        };
        if (kind is SpoCollectionKind.Sum or SpoCollectionKind.Min or SpoCollectionKind.Max)
        {
            if (field is not { Text: { } path } target || path.Contains('.') || op is not { } aggregateOp || value is null || hasInner)
                throw Missing(start);
            var childField = new FilterJsonReader(childType, options, stored).Resolve(target);
            if (childField.IsReference || childField.Type.IsEnum)
                throw new SpoFilterSyntaxException(target.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.NotFilterable);
            var comparison = FilterNodes.Operator(aggregateOp.Text) ?? throw new SpoFilterSyntaxException(
                aggregateOp.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator);
            return new SpoFilterCollection(name, kind, null, comparison)
            {
                AggregateField = childField.Name,
                AggregateLimit = Typed(childField, One(value)),
            };
        }
        if (field is not null)
            throw Missing(start);
        var countOperator = SpoComparisonOperator.Equal;
        var count = 0;
        if (kind == SpoCollectionKind.Count)
        {
            if (op is not { } countOp || value is null)
                throw Missing(start);
            countOperator = FilterNodes.Operator(countOp.Text) ?? throw new SpoFilterSyntaxException(countOp.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator);
            var number = One(value);
            if (number.Type != JsonTokenType.Number || !int.TryParse(number.Text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out count))
                throw new SpoFilterSyntaxException(number.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
        }
        else if (op is not null || value is not null || (kind == SpoCollectionKind.All && !hasInner))
        {
            throw Missing(start);
        }
        SpoFilterNode? condition = null;
        if (hasInner)
        {
            // The nested filter reads the child's fields, under the same limits (the terms are counted together).
            var nested = new FilterJsonReader(childType, options, stored) { terms = terms };
            condition = nested.Node(ref inner, depth + 1);
            terms = nested.terms;
        }
        return new SpoFilterCollection(name, kind, condition, countOperator, count);
    }

    private SpoFilterNode SubtypeNode(Scalar named, bool hasInner, ref Utf8JsonReader inner, int depth)
    {
        // A subtype condition or a condition over children inside one is refused: the probe is one level, scoped by the row scope.
        if (inSubtype)
            throw new SpoFilterSyntaxException(named.Position, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.FunctionCall);
        Type type;
        try
        {
            type = FilterFields.ResolveSubtype(entity, named.Text!, named.Position + 1, options.Subtypes); // Safe: Text() reads strings only.
        }
        catch (SpoFilterSyntaxException) when (stored)
        {
            // A stored filter names the class that is gone, as it names a field that is gone.
            throw new SpoStoredFilterException(named.Text!, entity.Name);
        }
        SpoFilterNode? condition = null;
        if (hasInner)
        {
            var nested = new FilterJsonReader(type, options, stored) { terms = terms, inSubtype = true };
            condition = nested.Node(ref inner, depth + 1);
            terms = nested.terms;
        }
        return new SpoFilterSubtype(type, condition);
    }

    private bool inSubtype;

    private (string Name, Type ChildType) ResolveCollection(Scalar collection)
    {
        try
        {
            return FilterFields.ResolveCollection(entity, collection.Text!, collection.Position + 1);
        }
        catch (SpoFilterSyntaxException failure) when (stored && failure.Reason is SpoFilterSyntaxError.UnknownName or SpoFilterSyntaxError.NotFilterable)
        {
            throw new SpoStoredFilterException(collection.Text!, entity.Name);
        }
    }

    private static SpoFilterNode Group(Scalar logic, List<SpoFilterNode> filters, int start)
    {
        switch (logic.Text)
        {
            case "and":
                return filters.Skip(1).Aggregate(filters[0], (left, right) => new SpoFilterAnd(left, right));
            case "or":
                return filters.Skip(1).Aggregate(filters[0], (left, right) => new SpoFilterOr(left, right));
            case "not":
                return filters.Count == 1 ? new SpoFilterNot(filters[0]) : throw Missing(start);
            default:
                throw new SpoFilterSyntaxException(logic.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator);
        }
    }

    private static SpoFilterNode Condition(FilterField field, Scalar op, Value? value, int start, bool refuseEmptyList)
    {
        if (value is null)
            throw Missing(start);
        if (FilterNodes.Operator(op.Text) is { } comparison)
        {
            FilterNodes.CheckOperator(field, comparison, op.Position, SpoFilterTokenKind.JsonValue);
            return FilterNodes.Comparison(field, comparison, Typed(field, One(value)), op.Position, SpoFilterTokenKind.JsonValue);
        }
        if (FilterNodes.Match(op.Text) is { } match)
        {
            FilterNodes.CheckMatch(field, op.Position, SpoFilterTokenKind.JsonValue);
            var text = One(value);
            return text.Type == JsonTokenType.String
                ? new SpoFilterStringMatch(field.Name, match, new SpoFilterLiteral(text.Text!)) // Safe: a JSON string has text.
                : throw new SpoFilterSyntaxException(text.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
        }
        if (op.Text != "in")
            throw new SpoFilterSyntaxException(op.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator);
        FilterNodes.CheckMembership(field, op.Position, SpoFilterTokenKind.JsonValue);
        // An empty list is what a lambda over an empty collection writes: false for every row, and true under "not".
        if (value.Items is not { } items || (refuseEmptyList && items.Count == 0))
            throw new SpoFilterSyntaxException(value.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
        return FilterNodes.Membership(field, [.. items.Select(item => Typed(field, item))]);
    }

    // Two fields of the row (card P1.F18.1), with the rules of the lambda builder; the stored forms are checked when it is rendered.
    private static SpoFilterNode Columns(FilterField left, Scalar op, FilterField right)
    {
        if (FilterNodes.Operator(op.Text) is not { } comparison)
            throw new SpoFilterSyntaxException(op.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator);
        if (left.IsReference || right.IsReference || left.Type != right.Type)
            throw new SpoFilterSyntaxException(op.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.OperatorNotAllowed);
        FilterNodes.CheckOperator(left, comparison, op.Position, SpoFilterTokenKind.JsonValue);
        return new SpoFilterColumnComparison(left.Name, comparison, right.Name);
    }

    // A node with a context value (D-164): the value is named, never written; it is read from the execution context when the filter is used.
    private SpoFilterNode Context(Scalar? field, Scalar op, Scalar named, Scalar? key, Value? value, int start)
    {
        var kind = named.Text switch
        {
            "UserId" => SpoFilterContextKind.UserId,
            "TenantId" => SpoFilterContextKind.TenantId,
            "CurrentCompanyId" => SpoFilterContextKind.CurrentCompanyId,
            "ActiveCompanyIds" => SpoFilterContextKind.ActiveCompanyIds,
            "Roles" => SpoFilterContextKind.Roles,
            "Item" => SpoFilterContextKind.Item,
            _ => throw new SpoFilterSyntaxException(named.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral),
        };
        if ((kind == SpoFilterContextKind.Item) != key is not null || key is { Text: "" })
            throw Missing(start);
        var notAllowed = new SpoFilterSyntaxException(op.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.OperatorNotAllowed);
        var isSet = kind is SpoFilterContextKind.ActiveCompanyIds or SpoFilterContextKind.Roles;

        if (field is null)
        {
            // A condition on the context only: a single value compared with null, or a set holding a constant.
            var item = value is null ? throw Missing(start) : One(value);
            if (!isSet && kind != SpoFilterContextKind.Item && FilterNodes.Operator(op.Text) is SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual
                && item.Type == JsonTokenType.Null)
                return new SpoFilterContextNullCheck(new SpoFilterContextValue(kind, ValueType(kind, typeof(object))), op.Text == "eq");
            if (isSet && op.Text == "contains" && item.Type == JsonTokenType.String)
            {
                object constant = kind == SpoFilterContextKind.Roles
                    ? item.Text!
                    : Guid.TryParseExact(item.Text, "D", out var company) ? company : throw new SpoFilterSyntaxException(item.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
                return new SpoFilterContextContains(new SpoFilterContextValue(kind, ValueType(kind, typeof(object))), constant);
            }
            throw notAllowed;
        }

        if (value is not null)
            throw Missing(start);
        var target = Resolve(field.Value);
        var type = ValueType(kind, target.Type);
        var named2 = new SpoFilterContextValue(kind, type, key?.Text);
        if (FilterNodes.Operator(op.Text) is { } comparison)
        {
            FilterNodes.CheckOperator(target, comparison, op.Position, SpoFilterTokenKind.JsonValue);
            return isSet || target.IsReference || type != target.Type ? throw notAllowed : new SpoFilterComparison(target.Name, comparison, named2);
        }
        if (FilterNodes.Match(op.Text) is { } match)
        {
            FilterNodes.CheckMatch(target, op.Position, SpoFilterTokenKind.JsonValue);
            return kind is SpoFilterContextKind.UserId or SpoFilterContextKind.Item ? new SpoFilterStringMatch(target.Name, match, named2) : throw notAllowed;
        }
        if (op.Text != "in")
            throw new SpoFilterSyntaxException(op.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnknownOperator);
        FilterNodes.CheckMembership(target, op.Position, SpoFilterTokenKind.JsonValue);
        return isSet && type == target.Type ? new SpoFilterIn(target.Name, named2) : throw notAllowed;
    }

    // The type of a context value, as the lambda builder names it; an item takes the type of the field it is compared with.
    private static Type ValueType(SpoFilterContextKind kind, Type field) => kind switch
    {
        SpoFilterContextKind.UserId or SpoFilterContextKind.Roles => typeof(string),
        SpoFilterContextKind.TenantId or SpoFilterContextKind.CurrentCompanyId or SpoFilterContextKind.ActiveCompanyIds => typeof(Guid),
        _ => field,
    };

    private FilterField Resolve(Scalar field)
    {
        try
        {
            return FilterFields.Resolve(entity, field.Text!, field.Position + 1); // Safe: Text() reads strings only; +1 skips the opening quote.
        }
        catch (SpoFilterSyntaxException failure) when (stored && failure.Reason is SpoFilterSyntaxError.UnknownName or SpoFilterSyntaxError.NotFilterable
            or SpoFilterSyntaxError.CollectionPath)
        {
            // A stored filter is checked again against the model of today: a field that is gone is named, so it can be found and fixed.
            throw new SpoStoredFilterException(field.Text!, entity.Name);
        }
    }

    private Scalar Flag(ref Utf8JsonReader reader)
    {
        Advance(ref reader);
        var scalar = ReadScalar(ref reader);
        return scalar.Type is JsonTokenType.True or JsonTokenType.False
            ? scalar
            : throw new SpoFilterSyntaxException(scalar.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral);
    }

    private static object? Typed(FilterField field, Scalar scalar) => scalar.Type switch
    {
        JsonTokenType.Null => null,
        JsonTokenType.True or JsonTokenType.False when field.Type == typeof(bool) && !field.IsReference => scalar.Type == JsonTokenType.True,
        JsonTokenType.Number => LiteralTyping.FromNumber(field, scalar.Text!, scalar.Position, SpoFilterTokenKind.JsonValue), // Safe: numbers keep their text.
        JsonTokenType.String => LiteralTyping.FromText(field, scalar.Text!, scalar.Position, SpoFilterTokenKind.JsonValue, json: true), // Safe: strings have text.
        _ => throw new SpoFilterSyntaxException(scalar.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.InvalidLiteral),
    };

    private static Scalar One(Value value) =>
        value.Single ?? throw new SpoFilterSyntaxException(value.Position, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.InvalidLiteral);

    private List<SpoFilterNode> Children(ref Utf8JsonReader reader, int depth)
    {
        Advance(ref reader);
        if (reader.TokenType != JsonTokenType.StartArray)
            throw Unexpected(ref reader);
        var children = new List<SpoFilterNode>();
        while (true)
        {
            Advance(ref reader);
            if (reader.TokenType == JsonTokenType.EndArray)
                return children;
            if (reader.TokenType != JsonTokenType.StartObject)
                throw Unexpected(ref reader);
            children.Add(Node(ref reader, depth + 1));
        }
    }

    private Scalar Text(ref Utf8JsonReader reader)
    {
        Advance(ref reader);
        var scalar = ReadScalar(ref reader);
        return scalar.Type == JsonTokenType.String
            ? scalar
            : throw new SpoFilterSyntaxException(scalar.Position, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.UnexpectedToken);
    }

    private Value ReadValue(ref Utf8JsonReader reader)
    {
        Advance(ref reader);
        var start = (int)reader.TokenStartIndex;
        if (reader.TokenType != JsonTokenType.StartArray)
            return new Value(ReadScalar(ref reader), null, start);
        var items = new List<Scalar>();
        while (true)
        {
            Advance(ref reader);
            if (reader.TokenType == JsonTokenType.EndArray)
                return new Value(null, items, start);
            if (items.Count == options.MaxListItems)
                throw new SpoFilterSyntaxException((int)reader.TokenStartIndex, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.ListTooLong);
            items.Add(ReadScalar(ref reader));
        }
    }

    private Scalar ReadScalar(ref Utf8JsonReader reader)
    {
        var at = (int)reader.TokenStartIndex;
        switch (reader.TokenType)
        {
            case JsonTokenType.String or JsonTokenType.Number:
                // The raw token is checked before it is unescaped or parsed.
                if (reader.ValueSpan.Length > options.MaxLiteralLength)
                    throw new SpoFilterSyntaxException(at, SpoFilterTokenKind.JsonValue, SpoFilterSyntaxError.LiteralTooLong);
                return new Scalar(reader.TokenType, reader.TokenType == JsonTokenType.String ? reader.GetString() : Encoding.UTF8.GetString(reader.ValueSpan), at);
            case JsonTokenType.True or JsonTokenType.False or JsonTokenType.Null:
                return new Scalar(reader.TokenType, null, at);
            default:
                throw Unexpected(ref reader);
        }
    }

    private static T? Once<T>(T? current, int position)
    {
        if (current is not null)
            throw new SpoFilterSyntaxException(position, SpoFilterTokenKind.JsonPropertyName, SpoFilterSyntaxError.DuplicateMember);
        return default;
    }

    private static bool Advance(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.Read();
        }
        catch (JsonException)
        {
            // The reader's message may quote the input; only the position is kept (D-32).
            throw new SpoFilterSyntaxException((int)reader.BytesConsumed, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.InvalidJson);
        }
    }

    private static SpoFilterSyntaxException Unexpected(ref Utf8JsonReader reader) => new((int)reader.TokenStartIndex,
        reader.TokenType is JsonTokenType.StartObject or JsonTokenType.EndObject or JsonTokenType.StartArray or JsonTokenType.EndArray
            ? SpoFilterTokenKind.JsonStructure
            : reader.TokenType == JsonTokenType.PropertyName ? SpoFilterTokenKind.JsonPropertyName : SpoFilterTokenKind.JsonValue,
        SpoFilterSyntaxError.UnexpectedToken);

    private static SpoFilterSyntaxException Missing(int start) => new(start, SpoFilterTokenKind.JsonStructure, SpoFilterSyntaxError.MissingMember);
}
