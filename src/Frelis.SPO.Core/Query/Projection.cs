using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;

namespace Frelis.SPO.Core.Query;

/// <summary>A <c>Select</c> into a single column, an anonymous type, or a type built by constructor or object initializer (S-05).</summary>
/// <remarks>
/// Only entity columns may appear, each used directly as a constructor argument or member value (or lifted to its nullable type).
/// The selector binds to database columns. The result is constructed from ordinal reads on <see cref="ISpoRowReader"/>
/// or a boxed row without materializing the entity or adding the result to the identity map.
/// </remarks>
internal sealed class Projection
{
    private static readonly Dictionary<Type, (Func<ISpoRowReader, int, object?> Read, object? Default)> ReaderMethods = new()
    {
        [typeof(Guid)] = (static (row, slot) => row.GetGuid(slot), default(Guid)),
        [typeof(short)] = (static (row, slot) => row.GetInt16(slot), default(short)),
        [typeof(int)] = (static (row, slot) => row.GetInt32(slot), default(int)),
        [typeof(long)] = (static (row, slot) => row.GetInt64(slot), default(long)),
        [typeof(double)] = (static (row, slot) => row.GetDouble(slot), default(double)),
        [typeof(float)] = (static (row, slot) => row.GetSingle(slot), default(float)),
        [typeof(decimal)] = (static (row, slot) => row.GetDecimal(slot), default(decimal)),
        [typeof(bool)] = (static (row, slot) => row.GetBoolean(slot), default(bool)),
        [typeof(byte)] = (static (row, slot) => row.GetByte(slot), default(byte)),
        [typeof(DateTime)] = (static (row, slot) => row.GetDateTime(slot), default(DateTime)),
        [typeof(DateTimeOffset)] = (static (row, slot) => row.GetDateTimeOffset(slot), default(DateTimeOffset)),
        [typeof(DateOnly)] = (static (row, slot) => row.GetDateOnly(slot), default(DateOnly)),
        [typeof(TimeOnly)] = (static (row, slot) => row.GetTimeOnly(slot), default(TimeOnly)),
        [typeof(string)] = (static (row, slot) => row.GetString(slot), null),
        [typeof(byte[])] = (static (row, slot) => row.GetBytes(slot), null),
    };

    private readonly Func<object?[], object?> construct;
    private readonly Func<object?, object?>[] convert;
    private readonly Func<ISpoRowReader, object?>? readRow;
    private Delegate? typedReader;

    private Projection(
        IReadOnlyList<string> columns,
        SchemaColumn?[] schemaColumns,
        int[] ordinals,
        Func<object?, object?>[] convert,
        Func<object?[], object?> construct,
        Func<ISpoRowReader, object?>? readRow)
    {
        Columns = columns;
        SchemaColumns = schemaColumns;
        Ordinals = ordinals;
        this.convert = convert;
        this.construct = construct;
        this.readRow = readRow;
    }

    /// <summary>The names of the columns to read, each once, in the order the rows will carry them.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>
    /// For a projection into an object initializer, the column each member is assigned from (card P1.F19.2), in the order written; the column
    /// is null for a member that is built from several (a complex value type). Empty for a constructor, a single column or a join.
    /// </summary>
    public IReadOnlyList<(string Member, string? Column)> MemberColumns { get; private init; } = [];

    /// <summary>The joins of the reference paths the projection reads (card P1.F18.2), parents first; empty for none.</summary>
    public IReadOnlyList<SpoReferenceJoin> Joins { get; private init; } = [];

    /// <summary>Computed value expressions parallel to <see cref="Columns"/> (card P1.F5e.2b); null when all slots are plain columns.</summary>
    public IReadOnlyList<SpoValueExpression?>? Expressions { get; private init; }

    /// <summary>The schema columns of <see cref="Columns"/>, in the same ordinal order (P1.F6a.5).</summary>
    public SchemaColumn?[] SchemaColumns { get; }

    /// <summary>The ordinals <c>0..Columns.Count - 1</c> for typed row reader bindings (P1.F6a.5).</summary>
    public int[] Ordinals { get; }

    /// <summary>The typed row reader, or null when a projected property has no typed getter (P1.F6a.5, P1.F6a.6).</summary>
    public Func<ISpoRowReader, T>? Reader<T>()
    {
        if (readRow is not { } read)
            return null;
        if (typedReader is Func<ISpoRowReader, T> cached)
            return cached;
        Func<ISpoRowReader, T> created = row => (T)read(row)!;
        typedReader = created;
        return created;
    }

    /// <summary>Builds the result from one boxed row carrying <see cref="Columns"/>.</summary>
    public object? Build(IReadOnlyList<object?> row)
    {
        var values = new object?[row.Count];
        for (var i = 0; i < values.Length; i++)
            values[i] = convert[i](row[i]);
        return construct(values);
    }

    /// <summary>Parses a selector, binding it once per shape of the selector for each entity (S-35).</summary>
    /// <remarks>A field read through references (<c>x.Customer.Name</c>, card P1.F18.2) needs <paramref name="joins"/> and
    /// <paramref name="findEntity"/>; it must be read as a nullable type, since a missing reference reads as null.</remarks>
    public static Projection Parse(LambdaExpression lambda, EntityInfo info, List<SpoReferenceJoin>? joins = null, Func<Type, EntityInfo?>? findEntity = null, QueryTranslator? translator = null)
    {
        var shape = ProjectionShape.Of(lambda);
        var projection = shape.Cacheable ? info.Projections.GetOrCreate(shape, () => Compile(lambda, info, findEntity, translator))
            : Compile(lambda, info, findEntity, translator);
        return WithJoins(projection, joins);
    }

    // A projection over reference paths brings the joins it reads; they join the query's, once per path, parents first.
    private static Projection WithJoins(Projection projection, List<SpoReferenceJoin>? joins)
    {
        if (projection.Joins.Count == 0)
            return projection;
        if (joins is null)
            throw SpoQueryNotSupportedException.ForOperator(projection.Joins[0].Path);
        foreach (var join in projection.Joins)
            if (!joins.Exists(j => j.Path == join.Path))
                joins.Add(join);
        return projection;
    }

    /// <summary>The classes of the joined sides a join's result reads (card P1.F18.29), the outer class not included; empty for any other projection.</summary>
    /// <remarks>The ObjectSpace checks the read grant of each before the statement runs and records their read audit, as for the outer class.</remarks>
    public IReadOnlyList<EntityInfo> JoinedEntities { get; private init; } = [];

    /// <summary>
    /// Parses the result selector of a <c>Join</c> over one or more joins (card P1.F18.29): the same rules as a <c>Select</c>, over the columns of
    /// every side, each side one parameter of <paramref name="sides"/>. The row carries each side's columns in side order. A side that a left join
    /// may leave empty is read only into types that take null (a nullable value type or a reference type), else SPO1013. Bound per query.
    /// </summary>
    public static Projection ParseJoin(Expression body, (ParameterExpression Parameter, EntityInfo Info, bool Nullable)[] sides, out IReadOnlyList<string>[] sideColumns)
    {
        var projection = CompileCore(body, [.. sides.Select(static s => (s.Parameter, s.Info))], out var names, nullable: [.. sides.Select(static s => s.Nullable)]);
        sideColumns = [.. names];
        return projection.With([.. sides.Skip(1).Select(static s => s.Info)]);
    }

    // A copy with another set of joined classes; the bound readers are shared.
    private Projection With(IReadOnlyList<EntityInfo> joined) => new(Columns, SchemaColumns, Ordinals, convert, construct, readRow)
    {
        Joins = Joins,
        MemberColumns = MemberColumns,
        Expressions = Expressions,
        JoinedEntities = joined,
    };

    internal Projection WithExpressions(IReadOnlyList<SpoValueExpression?>? expressions) =>
        new(Columns, SchemaColumns, Ordinals, convert, construct, readRow)
        {
            Joins = Joins,
            MemberColumns = MemberColumns,
            Expressions = expressions,
            JoinedEntities = JoinedEntities,
        };

    private static Projection Compile(LambdaExpression lambda, EntityInfo info, Func<Type, EntityInfo?>? findEntity, QueryTranslator? translator) =>
        CompileCore(lambda.Body, [(lambda.Parameters[0], info)], out _, findEntity, translator);

    private static Projection CompileCore(Expression lambdaBody, (ParameterExpression Parameter, EntityInfo Info)[] sources, out List<string>[] sideNames,
        Func<Type, EntityInfo?>? findEntity = null, QueryTranslator? translator = null, bool[]? nullable = null)
    {
        var pathJoins = new List<SpoReferenceJoin>();
        var names = sources.Select(_ => new List<string>()).ToArray();
        var schemas = sources.Select(_ => new List<SchemaColumn?>()).ToArray();
        var exprLists = sources.Select(_ => new List<SpoValueExpression?>()).ToArray();
        var hasExpressions = false;
        sideNames = names;
        var converters = sources.Select(_ => new List<Func<object?, object?>>()).ToArray();

        // The columns of every side are collected first; the second pass then knows where each side's columns start in the row.
        var final = false;
        var canReadTyped = true;
        // The column the last Column(...) call read, for the members of an object initializer (card P1.F19.2); null when it read several.
        string? current = null;
        var memberColumns = new List<(string Member, string? Column)>();
        Dictionary<Expression, SpoValueExpression>? boundComputed = null;

        ColumnReader Column(Expression e)
        {
            // The row-materializer pass reads the expression that the SQL-column pass already bound.
            // Do not run captured user code again, even for an uncached query.
            if (boundComputed?.TryGetValue(e, out var bound) == true)
                return ReadComputed(e.Type, bound);
            if (translator is not null && sources.Length == 1
                && (translator.ChildTotal(e, sources[0].Parameter) as SpoValueExpression ?? translator.ComputedExpression(e, sources[0].Parameter)) is { } computed)
            {
                (boundComputed ??= new(ReferenceEqualityComparer.Instance)).Add(e, computed);
                return ReadComputed(e.Type, computed);
            }

            // SpoFilterContext.RowTenant (card P1.F10.10): the hidden tenant column of the stored table, read as a Guid.
            if (e is MemberExpression { Expression: null, Member: var marker } && marker.DeclaringType == typeof(Frelis.SPO.Abstractions.Query.SpoFilterContext)
                && marker.Name == nameof(Frelis.SPO.Abstractions.Query.SpoFilterContext.RowTenant))
                return RowTenant();
            if (sources.Length == 1 && ReferencePaths.TrySplit(e, sources[0].Parameter, out var references, out var targetMember))
                return PathColumn(e, references, targetMember);
            var side = -1;
            var member = e;
            // Only the lift of a column to its nullable type is a conversion that changes nothing.
            if (e is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } && Nullable.GetUnderlyingType(e.Type) == operand.Type)
                member = operand;
            // x.ShipTo.City (card P1.F2b.12): a member column of a complex value type, named Owner.Member like its column property.
            if (sources.Length == 1 && QueryTranslator.ValuePathOf(member, sources[0].Parameter) is { } valuePath)
                return ReadColumn(0, valuePath, e.Type);
            // x.ShipTo: the whole value, built from its member columns; a nullable one is null when all of them are.
            if (member is MemberExpression { Expression: { } valueHolder, Member: var valueMember } && QueryTranslator.IsValueType(member.Type))
            {
                var valueSide = Array.FindIndex(sources, s => QueryTranslator.OwnerOf(valueHolder, valueMember.Name, s.Parameter) == s.Parameter);
                if (valueSide >= 0 && nullable is not null && nullable[valueSide])
                    throw SpoQueryNotSupportedException.ForValueType(valueMember.Name); // an empty side would build a value from NULL members
                if (valueSide >= 0)
                    return WholeValue(valueSide, valueMember.Name);
            }
            // x.Reference.Id reads the reference's own column, as its key property does: nothing is joined (D-83).
            if (member is MemberExpression { Member.Name: "Id", Expression: MemberExpression { Expression: ParameterExpression } reference }
                && typeof(Frelis.SPO.Abstractions.Entities.SPOLiteObject).IsAssignableFrom(reference.Type))
                member = reference;
            // ((Base)x).Member reads x's column; a cast to a narrower class is SPO1013 naming the member (card P1.F2b.7).
            if (member is MemberExpression { Expression: { } candidate, Member: var read })
                side = Array.FindIndex(sources, s => QueryTranslator.OwnerOf(candidate, read.Name, s.Parameter) == s.Parameter);
            if (member is not MemberExpression { Member: var m } || side < 0)
                throw SpoQueryNotSupportedException.ForOperator(e is MemberExpression ? "Select" : e.NodeType.ToString());
            // Card P1.F18.29 (D-46): a side a left join may leave empty reads NULL, so the value must be read into a type that takes null.
            if (nullable is not null && nullable[side])
            {
                if (e.Type.IsValueType && Nullable.GetUnderlyingType(e.Type) is null)
                    throw SpoQueryNotSupportedException.ForOperator(m.Name);
                canReadTyped = false; // the typed reader trusts the column's own nullability; the boxed row reads a NULL as null
            }
            return ReadColumn(side, m.Name, e.Type);
        }

        ColumnReader ReadComputed(Type resultType, SpoValueExpression computed)
        {
            var schema = Sql.SqlRenderer.SchemaOfExpression(sources[0].Info.Table, computed);
            if (schema.StorageType != QueryTranslator.StorageTypeOf(resultType)
                || (schema.IsNullable && resultType.IsValueType && Nullable.GetUnderlyingType(resultType) is null))
                throw SpoQueryNotSupportedException.ForOperator("Select");
            var position = exprLists[0].IndexOf(computed);
            if (position < 0)
            {
                position = names[0].Count;
                var name = "$function:" + position.ToString(System.Globalization.CultureInfo.InvariantCulture);
                names[0].Add(name);
                schemas[0].Add(schema with { Name = name });
                exprLists[0].Add(computed);
                converters[0].Add(static value => value);
            }
            current = names[0][position];
            hasExpressions = true;
            canReadTyped = false;
            return new(ProjectionMaterializer.ReadSlot(position, resultType));
        }

        ColumnReader WholeValue(int side, string propertyName)
        {
            var info = sources[side].Info;
            var owner = info.Metadata.Properties.FirstOrDefault(p => p.ValueType is not null && p.ClrName == propertyName);
            var type = owner?.ValueType;
            if (owner is null || type?.Create is not { } create || info.ValueTypeColumns(propertyName) is not { } columns)
                throw SpoQueryNotSupportedException.ForValueType(propertyName);
            // Every member is read boxed, so a null of a nullable value type is told from a default member.
            var parts = new ColumnReader[columns.Length];
            for (var i = 0; i < columns.Length; i++)
                parts[i] = ReadColumn(side, info.PropertyAt(columns[i]).ClrName, typeof(object), boxed: true);
            current = null;
            if (!final)
                return default;
            var boxed = ProjectionMaterializer.ReadWholeValue<object?[]>([.. parts.Select(static part => part.Boxed!)], create, owner.IsNullable);
            var typed = canReadTyped
                ? ProjectionMaterializer.ReadWholeValue<ISpoRowReader>([.. parts.Select(static part => part.Typed!)], create, owner.IsNullable)
                : null;
            return new(boxed, typed);
        }

        // The member column read as <type>, once per name and side; boxed, as object (a member of a complex value type).
        ColumnReader ReadColumn(int side, string columnProperty, Type type, bool boxed = false)
        {
            var info = sources[side].Info;
            var index = info.FindColumn(columnProperty);
            if (index < 0 && info.Alias(columnProperty) is { } aliasTree)
            {
                if (translator is null || sources.Length > 1)
                    throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.AliasNotSupportedHere,
                        Resources.CoreMessages.QueryAliasNotSupportedHere(columnProperty, "OrderBy, Select, GroupBy, an aggregate or a comparison"));
                var expr = translator.ExpandValueAlias(columnProperty, aliasTree, sources[side].Parameter);
                var aliasName = "$expr:" + columnProperty;
                var aliasSchema = Sql.SqlRenderer.SchemaOfExpression(info.Table, expr) with { Name = aliasName };
                current = aliasName;
                var aliasPos = names[side].IndexOf(aliasName);
                if (aliasPos < 0)
                {
                    aliasPos = names[side].Count;
                    names[side].Add(aliasName);
                    schemas[side].Add(aliasSchema);
                    exprLists[side].Add(expr);
                    hasExpressions = true;
                    canReadTyped = false;
                    var u = Nullable.GetUnderlyingType(type) ?? type;
                    converters[side].Add(u.IsEnum ? v => v is null ? null : Enum.ToObject(u, v) : v => v);
                }
                return new(ProjectionMaterializer.ReadSlot(aliasPos, type));
            }
            if (index < 0)
                throw SpoQueryNotSupportedException.ForOperator(columnProperty);
            var schemaColumn = info.Table.Columns[index];
            var property = info.PropertyAt(index);
            // D-93, card P1.F16.4: a projection reads columns by ordinal, with no key to open a protected value with.
            if (info.IsProtectedColumn(index))
                throw SpoQueryNotSupportedException.ForProtected(columnProperty);
            // A reference's column holds a key: it is read as that key (x.Reference.Id or the key property), never as the target object,
            // which would have to be loaded (D-83).
            if (!boxed && property.ReferencedType is not null && (Nullable.GetUnderlyingType(type) ?? type) != property.ClrType)
                throw SpoQueryNotSupportedException.ForOperator(columnProperty);
            var name = schemaColumn.Name;
            current = sources.Length == 1 ? name : null;
            var position = names[side].IndexOf(name);
            if (position < 0)
            {
                position = names[side].Count;
                names[side].Add(name);
                schemas[side].Add(schemaColumn);
                exprLists[side].Add(null);
                // The boxed row carries the stored integer of an enum; give the result the enum itself.
                var enumType = property.EnumUnderlyingType is not null ? property.ClrType : null;
                converters[side].Add(enumType is null ? v => v : v => v is null ? null : Enum.ToObject(enumType, v));
                // The provider's boxed read already decodes text and integer enums. Use it without
                // constructing a closed GetEnum<T> method from a runtime type.
                if (enumType is not null || !ReaderMethods.ContainsKey(property.ClrType))
                    canReadTyped = false;
            }
            if (!final)
                return default;
            var slot = position;
            for (var earlier = 0; earlier < side; earlier++)
                slot += names[earlier].Count;
            var directSlot = !boxed && !property.IsNullable && type == property.ClrType ? (int?)slot : null;
            return new(ProjectionMaterializer.ReadSlot(slot, type), canReadTyped ? ReadFromReader(slot, property, type) : null, directSlot);
        }

        // Card P1.F18.2: a field through references, from the query's LEFT JOIN; a missing reference reads as null, so the result type
        // must take null, and a reference object itself is never read (it would have to be loaded).
        ColumnReader PathColumn(Expression e, List<string> references, string member)
        {
            if (e.Type.IsValueType && Nullable.GetUnderlyingType(e.Type) is null)
                throw SpoQueryNotSupportedException.ForOperator(member);
            var (schemaColumn, property) = ReferencePaths.Resolve(sources[0].Info, references, member, findEntity, pathJoins);
            if (property is null || (property.ReferencedType is not null && (Nullable.GetUnderlyingType(e.Type) ?? e.Type) != property.ClrType))
                throw SpoQueryNotSupportedException.ForOperator(member);
            current = schemaColumn.Name;
            var position = names[0].IndexOf(schemaColumn.Name);
            if (position < 0)
            {
                position = names[0].Count;
                names[0].Add(schemaColumn.Name);
                schemas[0].Add(schemaColumn);
                exprLists[0].Add(null);
                var enumType = property.EnumUnderlyingType is not null ? property.ClrType : null;
                converters[0].Add(enumType is null ? v => v : v => v is null ? null : Enum.ToObject(enumType, v));
                canReadTyped = false; // the typed reader reads the base row's slots; a joined column goes through the boxed row
            }
            return new(ProjectionMaterializer.ReadSlot(position, e.Type));
        }

        ColumnReader RowTenant()
        {
            if (sources.Length != 1 || sources[0].Info.Table.StoredTable is not { TenantColumn: { } tenant } stored)
                throw SpoQueryNotSupportedException.ForOperator(nameof(Frelis.SPO.Abstractions.Query.SpoFilterContext.RowTenant));
            var position = names[0].IndexOf(tenant);
            if (position < 0)
            {
                position = names[0].Count;
                names[0].Add(tenant);
                schemas[0].Add(stored.Columns.First(c => string.Equals(c.Name, tenant, StringComparison.Ordinal)));
                exprLists[0].Add(null);
                converters[0].Add(v => v);
            }
            return new(ProjectionMaterializer.ReadSlot(position, typeof(Guid)), row => row.GetGuid(position));
        }

        void ReadShape(Expression expression)
        {
            if (expression is NewExpression creation)
            {
                if (creation.Constructor is null)
                    throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));
                foreach (var argument in creation.Arguments)
                    _ = Column(argument);
            }
            else if (expression is MemberInitExpression initializer)
            {
                ReadShape(initializer.NewExpression);
                foreach (var binding in initializer.Bindings)
                {
                    if (binding is not MemberAssignment assignment)
                        throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));
                    current = null;
                    _ = Column(assignment.Expression);
                    memberColumns.Add((assignment.Member.Name, current));
                }
            }
            else
                _ = Column(expression);
        }

        ReadShape(lambdaBody);
        if (names.Sum(n => n.Count) == 0)
            throw SpoQueryNotSupportedException.ForOperator(nameof(Queryable.Select));
        final = true;
        var construct = ProjectionMaterializer.Bind<object?[]>(lambdaBody, expression => Column(expression).Boxed!);
        var readRow = canReadTyped ? BindTyped() : null;

        Func<ISpoRowReader, object?> BindTyped()
        {
            if (SpoGeneratedProjections.FindTyped(lambdaBody) is { } direct)
            {
                var slots = ProjectionMaterializer.ReadsInConstructionOrder(lambdaBody, expression => Column(expression).DirectSlot);
                if (slots.All(static slot => slot.HasValue))
                {
                    var ordinals = slots.Select(static slot => slot.GetValueOrDefault()).ToArray();
                    return row => direct(row, ordinals);
                }
            }
            return ProjectionMaterializer.Bind<ISpoRowReader>(lambdaBody, expression => Column(expression).Typed!);
        }
        var schemaColumns = schemas.SelectMany(s => s).ToArray();
        var ordinals = Enumerable.Range(0, schemaColumns.Length).ToArray();
        var allExpressions = hasExpressions ? exprLists.SelectMany(e => e).ToArray() : null;
        return new Projection([.. names.SelectMany(n => n)], schemaColumns, ordinals, [.. converters.SelectMany(c => c)], construct, readRow)
        {
            Joins = pathJoins,
            MemberColumns = memberColumns,
            Expressions = allExpressions,
        };
    }

    private readonly record struct ColumnReader(Func<object?[], object?>? Boxed, Func<ISpoRowReader, object?>? Typed = null, int? DirectSlot = null);

    private static Func<ISpoRowReader, object?> ReadFromReader(int slot, PropertyMetadata property, Type targetType)
    {
        var getter = ReaderMethods[property.ClrType];
        var nullValue = targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null ? getter.Default : null;
        return property.IsNullable
            ? row => row.IsNull(slot) ? nullValue : getter.Read(row, slot)
            : row => getter.Read(row, slot);
    }
}
