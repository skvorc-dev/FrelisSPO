using System.Globalization;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// Writes a <see cref="SpoFilter"/> in the versioned JSON form (card P1.F18.5b): <c>{ "version": 1, "filter": { … } }</c>, where the
/// filter is the JSON tree of card P1.F18.5 that <see cref="FilterJsonReader"/> reads back into an equal filter.
/// </summary>
/// <remarks>
/// Values are written in the canonical forms of the reader: a <see cref="DateTime"/> in UTC with seven fraction digits and <c>Z</c>, a
/// <see cref="DateTimeOffset"/> with its offset, a <see cref="Guid"/> in the "D" form, an enum as its member name, a decimal as a string
/// (JavaScript cannot hold every decimal), a 64-bit integer as a number up to 2^53 and as a string above, bytes as Base64. A reference is
/// written as its key path (<c>Customer.Id</c>). Context values are written by name, never by their current value (D-164). Constant
/// nodes are <c>{ "constant": true }</c>. A left-nested chain of the same logic is written as one group, which the reader groups to the
/// left again, so the round trip gives the same tree.
/// </remarks>
internal static class FilterJsonWriter
{
    /// <summary>The version of the form this library writes, and the newest it reads.</summary>
    public const int Version = 1;

    private const long JavaScriptSafe = (1L << 53) - 1;

    /// <summary>The versioned JSON form of <paramref name="filter"/>.</summary>
    /// <exception cref="SpoQueryNotSupportedException">
    /// SPO1013: a node the form cannot express (a null check of a context item, a value of a type the reader does not read, an enum value
    /// that is no member of its enum).
    /// </exception>
    public static string Write(SpoFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", Version);
            json.WritePropertyName("filter");
            new Writer(filter.EntityType, json).Node(filter.Root);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal static JsonElement WriteComputed(SpoValueExpression expression)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
            new Writer(null, json).ScalarOperand(expression);
        using var document = JsonDocument.Parse(buffer.ToArray());
        return document.RootElement.Clone();
    }

    private sealed class Writer(Type? entity, Utf8JsonWriter json)
    {
        public void Node(SpoFilterNode node)
        {
            switch (node)
            {
                case SpoFilterConstant constant:
                    json.WriteStartObject();
                    json.WriteBoolean("constant", constant.Value);
                    json.WriteEndObject();
                    break;
                case SpoFilterAnd and:
                    Group("and", Chain(and, static n => n is SpoFilterAnd a ? (a.Left, a.Right) : null));
                    break;
                case SpoFilterOr or:
                    Group("or", Chain(or, static n => n is SpoFilterOr o ? (o.Left, o.Right) : null));
                    break;
                case SpoFilterNot not:
                    Group("not", [not.Operand]);
                    break;
                case SpoFilterAlias named:
                    json.WriteStartObject();
                    json.WriteString("alias", named.Name);
                    json.WriteEndObject();
                    break;
                case SpoFilterNullCheck check:
                    json.WriteStartObject();
                    json.WriteString("field", Path(check.Field));
                    json.WriteString("op", check.IsNull ? "eq" : "ne");
                    json.WriteNull("value");
                    json.WriteEndObject();
                    break;
                case SpoFilterComparison comparison:
                    Condition(comparison.Field, Operator(comparison.Operator), comparison.Value);
                    break;
                case SpoFilterScalarComparison scalar:
                    json.WriteStartObject();
                    json.WriteString("op", Operator(scalar.Operator));
                    json.WriteStartArray("scalar");
                    ScalarOperand(scalar.Left, preserveType: HasInferredResult(scalar.Right));
                    ScalarOperand(scalar.Right, preserveType: HasInferredResult(scalar.Left));
                    json.WriteEndArray();
                    json.WriteEndObject();
                    break;
                case SpoFilterColumnComparison columns:
                    json.WriteStartObject();
                    json.WriteString("field", Path(columns.Field));
                    json.WriteString("op", Operator(columns.Operator));
                    json.WriteString("column", Path(columns.Other));
                    json.WriteEndObject();
                    break;
                case SpoFilterStringMatch match:
                    Condition(match.Field, match.Kind switch
                    {
                        SpoStringMatchKind.StartsWith => "startswith",
                        SpoStringMatchKind.EndsWith => "endswith",
                        _ => "contains",
                    }, match.Text);
                    break;
                case SpoFilterIn membership:
                    Condition(membership.Field, "in", membership.Set);
                    break;
                case SpoFilterContextNullCheck check when check.Value.Kind != SpoFilterContextKind.Item:
                    json.WriteStartObject();
                    Context(check.Value);
                    json.WriteString("op", check.IsNull ? "eq" : "ne");
                    json.WriteNull("value");
                    json.WriteEndObject();
                    break;
                case SpoFilterCollection collection:
                    json.WriteStartObject();
                    json.WriteString("collection", collection.Collection);
                    json.WriteString("quantifier", collection.Kind switch
                    {
                        SpoCollectionKind.Any => "any",
                        SpoCollectionKind.All => "all",
                        SpoCollectionKind.Count => "count",
                        SpoCollectionKind.Sum => "sum",
                        SpoCollectionKind.Min => "min",
                        SpoCollectionKind.Max => "max",
                        _ => throw SpoQueryNotSupportedException.ForOperator(collection.Collection),
                    });
                    if (collection.Kind == SpoCollectionKind.Count)
                    {
                        json.WriteString("op", Operator(collection.CountOperator));
                        json.WriteNumber("value", collection.CountValue);
                    }
                    if (collection.AggregateField is { } field)
                    {
                        json.WriteString("field", field);
                        json.WriteString("op", Operator(collection.CountOperator));
                        if (collection.AggregateLimit is { } limit)
                        {
                            var child = entity is null ? throw SpoQueryNotSupportedException.ForOperator(collection.Collection)
                                : FilterFields.ResolveCollection(entity, collection.Collection, 0).ChildType;
                            json.WritePropertyName("value");
                            new Writer(child, json).Value(field, limit);
                        }
                        else
                        {
                            json.WriteNull("value");
                        }
                    }
                    if (collection.Inner is { } inner)
                    {
                        json.WritePropertyName("filter");
                        var child = entity is null ? throw SpoQueryNotSupportedException.ForOperator(collection.Collection)
                            : FilterFields.ResolveCollection(entity, collection.Collection, 0).ChildType;
                        new Writer(child, json).Node(inner);
                    }
                    json.WriteEndObject();
                    break;
                case SpoFilterSubtype subtype:
                    // Card P1.F18.25: the class by its model name, which the reader finds among SpoFilterOptions.Subtypes.
                    json.WriteStartObject();
                    json.WriteString("is", FilterFields.ModelName(subtype.Subtype));
                    if (subtype.Inner is { } condition)
                    {
                        json.WritePropertyName("filter");
                        new Writer(subtype.Subtype, json).Node(condition);
                    }
                    json.WriteEndObject();
                    break;
                case SpoFilterContextContains contains:
                    json.WriteStartObject();
                    Context(contains.Set);
                    json.WriteString("op", "contains");
                    json.WriteString("value", contains.Item is Guid company ? company.ToString("D") : (string)contains.Item); // Safe: the builders hold a Guid or a role name.
                    json.WriteEndObject();
                    break;
                default:
                    // The JSON form has no type for an item's null check (its value type comes from a field elsewhere).
                    throw SpoQueryNotSupportedException.ForOperator(node.ToString());
            }
        }

        private void Group(string logic, List<SpoFilterNode> filters)
        {
            json.WriteStartObject();
            json.WriteString("logic", logic);
            json.WriteStartArray("filters");
            foreach (var filter in filters)
                Node(filter);
            json.WriteEndArray();
            json.WriteEndObject();
        }

        // ((a AND b) AND c) is one group [a, b, c]: the reader folds a group to the left, so it reads the same tree back.
        private static List<SpoFilterNode> Chain(SpoFilterNode node, Func<SpoFilterNode, (SpoFilterNode Left, SpoFilterNode Right)?> split)
        {
            var rights = new Stack<SpoFilterNode>();
            var current = node;
            while (split(current) is { } pair)
            {
                rights.Push(pair.Right);
                current = pair.Left;
            }
            var items = new List<SpoFilterNode>(rights.Count + 1) { current };
            items.AddRange(rights);
            return items;
        }

        private static bool HasInferredResult(SpoValueExpression operand) => operand is SpoRegisteredFunctionOperand { DeclaredType: null }
            or SpoCollectionValueExpression { RegisteredAggregate: { DeclaredType: null } };

        public void ScalarOperand(SpoValueExpression operand, bool preserveType = false)
        {
            json.WriteStartObject();
            switch (operand)
            {
                case SpoColumnValueExpression field:
                    json.WriteString("field", field.Column);
                    break;
                case DeferredFilterOperand deferred:
                    json.WriteStartArray("untyped");
                    json.WriteStringValue(deferred.Kind.ToString());
                    json.WriteStringValue(deferred.Text);
                    json.WriteEndArray();
                    break;
                case SpoConstantValueExpression typed when preserveType:
                    json.WriteStartArray("typed");
                    json.WriteStringValue(typed.StorageType.ToString());
                    if (typed.Value is null)
                        json.WriteNullValue();
                    else
                        Value(null, typed.Value);
                    json.WriteEndArray();
                    break;
                case SpoConstantValueExpression { Value: null }:
                    json.WriteNull("value");
                    break;
                case SpoConstantValueExpression literal:
                    json.WritePropertyName(literal.StorageType switch
                    {
                        Abstractions.Schema.SpoStorageType.Decimal => "decimal",
                        Abstractions.Schema.SpoStorageType.Double => "double",
                        Abstractions.Schema.SpoStorageType.Int64 => "long",
                        _ => "value",
                    });
                    Value(null, literal.Value!);
                    break;
                case SpoRegisteredFunctionOperand registered:
                    json.WriteStartArray("registered");
                    json.WriteStringValue(registered.Name);
                    if (registered.DeclaredType is { } declared)
                        json.WriteStringValue(declared.ToString());
                    else
                        json.WriteNullValue();
                    json.WriteStartArray();
                    foreach (var argument in registered.Operands)
                    {
                        if (argument is not (SpoConstantValueExpression or SpoColumnValueExpression or DeferredFilterOperand))
                            throw SpoQueryNotSupportedException.ForOperator("registered scalar operand");
                        ScalarOperand(argument, preserveType: true);
                    }
                    json.WriteEndArray();
                    json.WriteEndArray();
                    break;
                case SpoFunctionValueExpression function:
                    json.WritePropertyName(function.Function.ToString());
                    ScalarOperand(function.Operand);
                    break;
                case SpoCollectionValueExpression { RegisteredAggregate: { } aggregate } total:
                    json.WriteStartArray("registeredAggregate");
                    json.WriteStringValue(total.Collection);
                    ScalarOperand(aggregate);
                    json.WriteEndArray();
                    break;
                case SpoCollectionValueExpression total:
                    json.WriteStartObject("childTotal");
                    json.WriteString("collection", total.Collection);
                    json.WriteString("kind", total.Kind switch
                    {
                        SpoCollectionKind.Count => "count",
                        SpoCollectionKind.Sum => "sum",
                        SpoCollectionKind.Min => "min",
                        SpoCollectionKind.Max => "max",
                        _ => throw SpoQueryNotSupportedException.ForOperator(total.Collection),
                    });
                    if (total.Field is { } childField)
                        json.WriteString("field", childField);
                    json.WriteEndObject();
                    break;
                case SpoArithmeticValueExpression arithmetic:
                    json.WriteStartArray(arithmetic.Operator.ToString());
                    ScalarOperand(arithmetic.Left);
                    ScalarOperand(arithmetic.Right);
                    json.WriteEndArray();
                    break;
                default:
                    throw SpoQueryNotSupportedException.ForOperator("scalar operand");
            }
            json.WriteEndObject();
        }

        private void Condition(string field, string op, SpoFilterOperand operand)
        {
            json.WriteStartObject();
            json.WriteString("field", Path(field));
            json.WriteString("op", op);
            switch (operand)
            {
                case SpoFilterLiteral literal:
                    json.WritePropertyName("value");
                    Value(field, literal.Value);
                    break;
                case SpoFilterLiteralSet set:
                    json.WriteStartArray("value");
                    foreach (var value in set.Values)
                        Value(field, value);
                    json.WriteEndArray();
                    break;
                case SpoFilterContextValue context:
                    Context(context);
                    break;
                default:
                    throw SpoQueryNotSupportedException.ForOperator(operand.ToString());
            }
            json.WriteEndObject();
        }

        private void Context(SpoFilterContextValue value)
        {
            json.WriteString("context", value.Kind.ToString());
            if (value.Kind == SpoFilterContextKind.Item)
                json.WriteString("key", value.Key);
        }

        // A reference is written as its key path, so an order comparison of the key reads back (the bare reference takes equality only).
        private string Path(string field) => Field(field) is { IsReference: true } ? field + ".Id" : field;

        private FilterField? Field(string field) => entity is null ? null : FilterFields.Resolve(entity, field, 0);

        private void Value(string? field, object value)
        {
            switch (value)
            {
                case string text:
                    // The JSON writer would put another character in the place of a lone surrogate (a saved filter, a remote query).
                    if (Data.UnicodeText.HasLoneSurrogate(text))
                        throw Data.SpoValueException.TextNotUnicode(entity?.Name ?? "?", field ?? "?");
                    json.WriteStringValue(text);
                    return;
                case bool flag:
                    json.WriteBooleanValue(flag);
                    return;
                case Guid guid:
                    json.WriteStringValue(guid.ToString("D"));
                    return;
                case DateTime moment:
                    json.WriteStringValue(moment.ToUniversalTime().ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffff'Z'", CultureInfo.InvariantCulture));
                    return;
                case DateTimeOffset stamp:
                    json.WriteStringValue(stamp.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fffffffzzz", CultureInfo.InvariantCulture));
                    return;
                case DateOnly day:
                    json.WriteStringValue(day.ToString("yyyy'-'MM'-'dd", CultureInfo.InvariantCulture));
                    return;
                case TimeOnly time:
                    json.WriteStringValue(time.ToString("HH':'mm':'ss'.'fffffff", CultureInfo.InvariantCulture));
                    return;
                case decimal number:
                    json.WriteStringValue(number.ToString(CultureInfo.InvariantCulture));
                    return;
                case double number:
                    if (!double.IsFinite(number))
                        throw SpoQueryNotSupportedException.ForInfinityInJson();
                    json.WriteNumberValue(number);
                    return;
                case byte[] bytes:
                    json.WriteBase64StringValue(bytes);
                    return;
                case int or uint or long when field is not null && Field(field) is { Type.IsEnum: true } enumField:
                    // The tree holds an enum as its underlying value, as C# compares it; the form names the member.
                    var member = Enum.GetName(enumField.Type, Enum.ToObject(enumField.Type, value))
                        ?? throw SpoQueryNotSupportedException.ForColumn(field, enumField.Type.Name);
                    json.WriteStringValue(member);
                    return;
                case int number:
                    json.WriteNumberValue(number);
                    return;
                case long number when number is >= -JavaScriptSafe and <= JavaScriptSafe:
                    json.WriteNumberValue(number);
                    return;
                case long number:
                    json.WriteStringValue(number.ToString(CultureInfo.InvariantCulture));
                    return;
                default:
                    throw SpoQueryNotSupportedException.ForColumn(field ?? "scalar operand", value.GetType().Name);
            }
        }

        private static string Operator(SpoComparisonOperator op) => op switch
        {
            SpoComparisonOperator.Equal => "eq",
            SpoComparisonOperator.NotEqual => "ne",
            SpoComparisonOperator.LessThan => "lt",
            SpoComparisonOperator.LessThanOrEqual => "le",
            SpoComparisonOperator.GreaterThan => "gt",
            _ => "ge",
        };
    }
}
