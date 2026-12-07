using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Query;

namespace Frelis.SPO.Core.Query;

/// <summary>
/// The hand-written recursive-descent parser of the text filter grammar (card P1.F18.5, D-91, D-32): a closed grammar fixed at build time,
/// no functions, no raw SQL, every value a parameter.
/// </summary>
/// <remarks>
/// <code>
/// filter     := or
/// or         := and ( 'or' and )*
/// and        := unary ( 'and' unary )*
/// unary      := 'not' unary | '(' or ')' | condition
/// condition  := name ( 'eq' | 'ne' | 'gt' | 'ge' | 'lt' | 'le' ) value
///             | name ( 'contains' | 'startswith' | 'endswith' ) value
///             | name 'in' '(' value ( ',' value )* ')'
///             | collection '.' ( 'any' | 'all' ) '(' [ or ] ')'
///             | 'is' '(' class [ ',' or ] ')'        (card P1.F18.25; class: a name from SpoFilterOptions.Subtypes)
/// value      := text | number | 'true' | 'false' | 'null' | '?'
/// </code>
/// Keywords are ASCII and case-insensitive; names are exact. <c>and</c> binds tighter than <c>or</c>, both group to the left, as
/// <c>&amp;&amp;</c> and <c>||</c> do, so the tree equals the lambda's. Depth counts each parenthesis group and each <c>not</c>.
/// </remarks>
internal sealed class FilterParser
{
    private Type entity;
    private readonly FilterLexer lexer;
    private readonly SpoFilterOptions options;
    private readonly IReadOnlyList<object?> args;
    private int nextArgument;
    private int terms;
    private int depth;

    private FilterParser(Type entity, string text, SpoFilterOptions options, IReadOnlyList<object?> args)
    {
        this.entity = entity;
        this.options = options;
        this.args = args;
        lexer = new FilterLexer(text, options);
    }

    /// <summary>Parses <paramref name="text"/> into a filter over <paramref name="entity"/>; each <c>?</c> takes the next of <paramref name="args"/>.</summary>
    public static SpoFilter Parse(Type entity, string text, SpoFilterOptions options, IReadOnlyList<object?> args)
    {
        var parser = new FilterParser(entity, text, options, args);
        if (parser.lexer.Peek().Kind == SpoFilterTokenKind.End)
            throw new SpoFilterSyntaxException(0, SpoFilterTokenKind.End, SpoFilterSyntaxError.Empty);
        var root = parser.Or();
        var end = parser.lexer.Peek();
        if (end.Kind != SpoFilterTokenKind.End)
            throw new SpoFilterSyntaxException(end.Position, end.Kind, SpoFilterSyntaxError.UnexpectedToken);
        if (parser.nextArgument != parser.args.Count)
            throw new SpoFilterSyntaxException(end.Position, SpoFilterTokenKind.End, SpoFilterSyntaxError.ArgumentCount);
        return new SpoFilter(entity, root);
    }

    private SpoFilterNode Or()
    {
        var left = And();
        while (lexer.Peek().Is("or"))
        {
            lexer.Next();
            left = new SpoFilterOr(left, And());
        }
        return left;
    }

    private SpoFilterNode And()
    {
        var left = Unary();
        while (lexer.Peek().Is("and"))
        {
            lexer.Next();
            left = new SpoFilterAnd(left, Unary());
        }
        return left;
    }

    private SpoFilterNode Unary()
    {
        var token = lexer.Peek();
        // 'not' followed by an operator is a field named "not", not a negation.
        if (token.Is("not") && !IsConditionOperator(lexer.Peek(1)))
        {
            lexer.Next();
            Enter(token);
            var negated = new SpoFilterNot(Unary());
            depth--;
            return negated;
        }
        if (token.Kind == SpoFilterTokenKind.OpenParenthesis)
        {
            lexer.Next();
            Enter(token);
            var group = Or();
            Expect(SpoFilterTokenKind.CloseParenthesis);
            depth--;
            return group;
        }
        return Condition();
    }

    private void Enter(FilterToken token)
    {
        if (++depth > options.MaxDepth)
            throw new SpoFilterSyntaxException(token.Position, token.Kind, SpoFilterSyntaxError.TooDeep);
    }

    private SpoFilterNode Condition()
    {
        var name = lexer.Next();
        // A field may be spelled like a keyword ("In", "Desc"); it is a name when an operator follows.
        if (name.Kind != SpoFilterTokenKind.Name && !(name.Kind == SpoFilterTokenKind.Keyword && IsConditionOperator(lexer.Peek())))
            throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.UnexpectedToken);
        if (++terms > options.MaxTerms)
            throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.TooManyTerms);
        if (lexer.Peek().Kind == SpoFilterTokenKind.OpenParenthesis && name.Kind == SpoFilterTokenKind.Name
            && string.Equals(name.Text, "is", StringComparison.OrdinalIgnoreCase))
            return SubtypeCall(name);
        if (lexer.Peek().Kind == SpoFilterTokenKind.OpenParenthesis)
            return name.Text is { } called && CollectionCall(name, called) is { } collection
                ? collection
                : throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.FunctionCall);
        // Card P1.F5e.5: a boolean alias is a condition by itself ("IsOpenUnpaid", "not IsOpenUnpaid"); it takes no operator and no value.
        if (FilterFields.IsAlias(entity, name.Text!))
        {
            var next = lexer.Peek();
            if (IsConditionOperator(next))
                throw new SpoFilterSyntaxException(next.Position, next.Kind, SpoFilterSyntaxError.OperatorNotAllowed);
            return new SpoFilterAlias(name.Text!);
        }
        var field = FilterFields.Resolve(entity, name.Text!, name.Position); // Safe: a name or keyword token has text.

        var op = lexer.Next();
        if (!IsConditionOperator(op))
        {
            throw new SpoFilterSyntaxException(op.Position, op.Kind,
                op.Kind is SpoFilterTokenKind.Name or SpoFilterTokenKind.Keyword ? SpoFilterSyntaxError.UnknownOperator : SpoFilterSyntaxError.UnexpectedToken);
        }
        if (FilterNodes.Operator(op.Keyword) is { } comparison)
        {
            FilterNodes.CheckOperator(field, comparison, op.Position, op.Kind);
            return FilterNodes.Comparison(field, comparison, Value(field), op.Position, op.Kind);
        }
        if (FilterNodes.Match(op.Keyword) is { } match)
        {
            FilterNodes.CheckMatch(field, op.Position, op.Kind);
            var at = lexer.Peek();
            return Value(field) is string text
                ? new SpoFilterStringMatch(field.Name, match, new SpoFilterLiteral(text))
                : throw new SpoFilterSyntaxException(at.Position, at.Kind, at.Kind == SpoFilterTokenKind.Placeholder ? SpoFilterSyntaxError.ArgumentType : SpoFilterSyntaxError.InvalidLiteral);
        }
        FilterNodes.CheckMembership(field, op.Position, op.Kind);
        return FilterNodes.Membership(field, List(field));
    }

    // Lines.any(Amount gt 10), Lines.all(Amount gt 10), Lines.any() (card P1.F18.11, D-165): the only calls of the grammar. The inner filter
    // reads the child's fields and counts toward the same limits.
    private SpoFilterNode? CollectionCall(FilterToken name, string called)
    {
        var dot = called.LastIndexOf('.');
        if (dot <= 0)
            return null;
        var kind = called[(dot + 1)..].ToLowerInvariant() switch { "any" => SpoCollectionKind.Any, "all" => SpoCollectionKind.All, _ => (SpoCollectionKind?)null };
        if (kind is null)
            return null;
        if (inSubtype)
            throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.FunctionCall);
        var (collection, child) = FilterFields.ResolveCollection(entity, called[..dot], name.Position);
        Expect(SpoFilterTokenKind.OpenParenthesis);
        SpoFilterNode? inner = null;
        if (kind == SpoCollectionKind.All || lexer.Peek().Kind != SpoFilterTokenKind.CloseParenthesis)
        {
            Enter(name);
            var outer = entity;
            entity = child;
            inner = Or();
            entity = outer;
            depth--;
        }
        Expect(SpoFilterTokenKind.CloseParenthesis);
        return new SpoFilterCollection(collection, kind.Value, inner);
    }

    // is(CreditNote) and is(CreditNote, Reason eq 'a') (card P1.F18.25): the row is of a class at or below the filter's class, named among
    // SpoFilterOptions.Subtypes, and the condition reads that class's fields. A subtype condition or a condition over children inside one is
    // refused: the probe is one level, scoped by the row scope.
    private SpoFilterNode SubtypeCall(FilterToken name)
    {
        if (inSubtype)
            throw new SpoFilterSyntaxException(name.Position, name.Kind, SpoFilterSyntaxError.FunctionCall);
        Expect(SpoFilterTokenKind.OpenParenthesis);
        var typeName = lexer.Next();
        if (typeName.Kind != SpoFilterTokenKind.Name)
            throw new SpoFilterSyntaxException(typeName.Position, typeName.Kind, SpoFilterSyntaxError.UnexpectedToken);
        var subtype = FilterFields.ResolveSubtype(entity, typeName.Text!, typeName.Position, options.Subtypes); // Safe: a name token has text.
        SpoFilterNode? inner = null;
        if (lexer.Peek().Kind == SpoFilterTokenKind.Comma)
        {
            lexer.Next();
            Enter(name);
            var outer = entity;
            entity = subtype;
            inSubtype = true;
            inner = Or();
            inSubtype = false;
            entity = outer;
            depth--;
        }
        Expect(SpoFilterTokenKind.CloseParenthesis);
        return new SpoFilterSubtype(subtype, inner);
    }

    private bool inSubtype;

    private List<object?> List(FilterField field)
    {
        Expect(SpoFilterTokenKind.OpenParenthesis);
        var values = new List<object?>();
        while (true)
        {
            var at = lexer.Peek();
            if (values.Count == options.MaxListItems)
                throw new SpoFilterSyntaxException(at.Position, at.Kind, SpoFilterSyntaxError.ListTooLong);
            values.Add(Value(field));
            var next = lexer.Next();
            if (next.Kind == SpoFilterTokenKind.CloseParenthesis)
                return values;
            if (next.Kind != SpoFilterTokenKind.Comma)
                throw new SpoFilterSyntaxException(next.Position, next.Kind, SpoFilterSyntaxError.UnexpectedToken);
        }
    }

    private object? Value(FilterField field)
    {
        var token = lexer.Next();
        switch (token.Kind)
        {
            case SpoFilterTokenKind.Placeholder:
                if (nextArgument >= args.Count)
                    throw new SpoFilterSyntaxException(token.Position, token.Kind, SpoFilterSyntaxError.ArgumentCount);
                return LiteralTyping.FromArgument(field, args[nextArgument++], token.Position);
            case SpoFilterTokenKind.String or SpoFilterTokenKind.Number:
            case SpoFilterTokenKind.Keyword when token.Keyword is "null" or "true" or "false":
                return LiteralTyping.FromToken(field, token);
            default:
                throw new SpoFilterSyntaxException(token.Position, token.Kind, SpoFilterSyntaxError.UnexpectedToken);
        }
    }

    private void Expect(SpoFilterTokenKind kind)
    {
        var token = lexer.Next();
        if (token.Kind != kind)
            throw new SpoFilterSyntaxException(token.Position, token.Kind, SpoFilterSyntaxError.UnexpectedToken);
    }

    private static bool IsConditionOperator(FilterToken token) =>
        token.Kind == SpoFilterTokenKind.Keyword && (FilterNodes.Operator(token.Keyword) is not null || FilterNodes.Match(token.Keyword) is not null || token.Keyword == "in");
}
