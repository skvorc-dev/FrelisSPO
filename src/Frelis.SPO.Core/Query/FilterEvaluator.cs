using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Data;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Resources;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Text;

namespace Frelis.SPO.Core.Query;

/// <summary>Evaluates a <see cref="SpoFilter"/> against one object the commit already holds (card P1.F10.6b, D-88, D-46, D-61, D-30).</summary>
/// <remarks>
/// <para>
/// The rules are exactly those of <see cref="FilterRenderer"/>, so a filter selects in memory the rows it selects in SQL: strings compare
/// ordinally, by Unicode code point, as the UTF-8 bytes of SQLite and the <c>"C"</c> collation of PostgreSQL do (no culture API);
/// <see cref="Guid"/> only by equality and membership; a <see cref="DateTime"/> as UTC ticks (local converted, unspecified refused with
/// SPO1013); a <see cref="DateTimeOffset"/> by instant; an enum by its value (stored as text it takes only <c>==</c> and <c>!=</c>); C# null
/// semantics made two-valued (a comparison with null is false except <c>==</c> and <c>!=</c>); an empty set matches nothing.
/// </para>
/// <para>
/// Values are read through the generated typed row code of the metadata (D-107), without reflection and without boxing, so an evaluation
/// of a filter without string matches allocates nothing; an entity without generated row code is read through the generated getters,
/// which box.
/// Original values (as of load or the last commit) come from the object's old-value store (D-106).
/// </para>
/// <para>
/// It evaluates single objects only; a query is never evaluated in memory (no client-side query evaluation). A provider rule of the SQL
/// side (a <c>decimal</c> stored as text on SQLite) does not apply here: memory compares those values exactly. Immutable and thread-safe;
/// an object is not (D-106), so one object is evaluated on one thread at a time.
/// </para>
/// </remarks>
internal sealed class FilterEvaluator
{
    private readonly EntityInfo info;
    private readonly Node root;
    private readonly int[] columns;
    private readonly int[]? slotColumns;
    private readonly PathRead[] paths; // card P1.F18.2: fields read through references, each at index Columns.Count + its position

    // A field read through references: for each reference, its owner's class, its column and its association; then the target's column.
    private sealed record PathRead(string Field, (EntityInfo Owner, int Column, AssociationMetadata Association)[] Steps, EntityInfo Target, int Column);

    [ThreadStatic]
    private static Row? spare;

    private FilterEvaluator(SpoFilter filter, EntityInfo info, Func<Type, EntityInfo?>? findEntity)
    {
        this.info = info;
        Filter = filter;
        var read = new SortedSet<int>();
        var pathReads = new List<PathRead>();
        var builder = new Builder(info, read, pathReads, findEntity);
        root = builder.Node(filter.Root);
        ReadsCompany = builder.ReadsCompany;
        ReadsCollection = builder.ReadsCollection;
        columns = [.. read];
        paths = [.. pathReads];
        if (info.HasRowSlots)
        {
            var slotCount = 0;
            for (var c = 0; c < info.Table.Columns.Count; c++)
                slotCount = Math.Max(slotCount, info.RowSlot(c) + 1);
            slotColumns = new int[slotCount];
            Array.Fill(slotColumns, -1);
            foreach (var column in columns)
                slotColumns[info.RowSlot(column)] = column;
        }
    }

    /// <summary>The name of the first collection a filter asks about (card P1.F18.11), or null for a filter without such a condition.</summary>
    internal static string? CollectionOf(SpoFilter filter) => CollectionOf(filter.Root);

    private static string? CollectionOf(SpoFilterNode node) => node switch
    {
        SpoFilterCollection c => c.Collection,
        SpoFilterAnd a => CollectionOf(a.Left) ?? CollectionOf(a.Right),
        SpoFilterOr o => CollectionOf(o.Left) ?? CollectionOf(o.Right),
        SpoFilterNot n => CollectionOf(n.Operand),
        _ => null,
    };

    /// <summary>The filter this evaluator evaluates.</summary>
    public SpoFilter Filter { get; }

    /// <summary>Whether the filter names the row's hidden company (card P1.F14.6): the caller passes the company the ObjectSpace knows for the object.</summary>
    public bool ReadsCompany { get; }

    /// <summary>Whether the filter, its aliases included, asks about the children of a collection (card P1.F18.30).</summary>
    public bool ReadsCollection { get; }

    /// <summary>Prepares <paramref name="filter"/> for objects of <paramref name="info"/>: fields are resolved and constants coerced once.</summary>
    /// <param name="filter">The filter.</param>
    /// <param name="info">The entity of the objects it evaluates; the filter's entity type or a class derived from it.</param>
    /// <returns>The evaluator.</returns>
    /// <exception cref="ArgumentException">The filter is for an entity type that <paramref name="info"/>'s objects are not.</exception>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013 for anything the SQL rendering refuses for every provider.</exception>
    /// <param name="findEntity">The classes of the model, for a filter that reads fields through references (card P1.F18.2); without it such a filter is SPO1013.</param>
    public static FilterEvaluator Create(SpoFilter filter, EntityInfo info, Func<Type, EntityInfo?>? findEntity = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(info);
        if (Watch.Value is { } created)
            created.Value++;
        return new FilterEvaluator(filter, info, findEntity);
    }

    /// <summary>
    /// For the tests (card P1.F10.7): while set on the current flow, counts the evaluators made, so a test proves that a query path
    /// never evaluates a filter in memory. Null otherwise, which costs one read per evaluator made.
    /// </summary>
    internal static AsyncLocal<System.Runtime.CompilerServices.StrongBox<int>?> Watch { get; } = new();

    /// <summary>Whether <paramref name="entity"/> matches the filter, with the values of <paramref name="context"/>.</summary>
    /// <param name="entity">A tracked object of the evaluator's entity.</param>
    /// <param name="context">The ObjectSpace's execution context; null reads every context value as null and every set as empty.</param>
    /// <param name="original">True reads the values as of load or the last commit ("the old row matches"); false the current values.</param>
    /// <param name="company">The object's company, for a filter that names it (<see cref="ReadsCompany"/>); null matches no company.</param>
    /// <returns>True when the object matches; never unknown.</returns>
    /// <exception cref="SpoQueryNotSupportedException">SPO1013 when a field the filter reads holds a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Unspecified"/>, or a context value cannot be compared exactly (the same errors as the SQL rendering).</exception>
    public bool Matches(SPOLiteObject entity, ISpoExecutionContext? context, bool original = false, Guid? company = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (Filter.EntityType is { } type && !type.IsInstanceOfType(entity))
            throw new ArgumentException(AbstractionsMessages.FilterEntityMismatch, nameof(entity));
        // A getter a hand-written property runs while the row is read could evaluate another filter; that one gets its own row.
        var row = spare ?? new Row();
        spare = null;
        try
        {
            row.Load(this, entity, context, original);
            row.Company = company;
            return root.Matches(row);
        }
        finally
        {
            row.Clear();
            spare = row;
        }
    }

    // ---- Values ----

    private enum ValueKind : byte
    {
        Null,
        Integer,
        Real,
        Decimal,
        Guid,
        Text,
        Binary,
        UnspecifiedTime,
    }

    /// <summary>A value as memory compares it, without boxing: integers, enums, booleans and times as one <see cref="long"/>.</summary>
    private readonly struct Value
    {
        private Value(ValueKind kind, long integer = 0, double real = 0, decimal number = 0, Guid guid = default, string? text = null, byte[]? bytes = null)
        {
            Kind = kind;
            Integer = integer;
            Real = real;
            Number = number;
            Guid = guid;
            Text = text;
            Bytes = bytes;
        }

        public ValueKind Kind { get; }

        public long Integer { get; }

        public double Real { get; }

        public decimal Number { get; }

        public Guid Guid { get; }

        public string? Text { get; }

        public byte[]? Bytes { get; }

        public bool IsNull => Kind == ValueKind.Null;

        public static Value Null => default;

        public static Value Unspecified => new(ValueKind.UnspecifiedTime);

        public static Value Of(byte[]? value) => value is null ? Null : new(ValueKind.Binary, bytes: value);

        public static Value Of(long value) => new(ValueKind.Integer, integer: value);

        public static Value Of(double value) => new(ValueKind.Real, real: value);

        public static Value Of(decimal value) => new(ValueKind.Decimal, number: value);

        public static Value Of(Guid value) => new(ValueKind.Guid, guid: value);

        public static Value Of(Guid? value) => value is { } guid ? Of(guid) : Null;

        public static Value Of(string? value) => value is null ? Null : new(ValueKind.Text, text: value);

        // UTC ticks: a local time is converted; an unspecified one is kept as such and refused when it is compared.
        public static Value Of(DateTime value) => value.Kind switch
        {
            DateTimeKind.Utc => Of(value.Ticks),
            DateTimeKind.Local => Of(value.ToUniversalTime().Ticks),
            _ => Unspecified,
        };

        public static Value Of(DateTimeOffset value) => Of(value.UtcTicks);

        /// <summary>A boxed value as memory compares it; unboxing allocates nothing.</summary>
        public static Value From(object? value) => value switch
        {
            null => Null,
            string text => Of(text),
            Guid guid => Of(guid),
            bool flag => Of(flag ? 1L : 0L),
            double real => Of(real),
            float real => Of((double)real),
            decimal number => Of(number),
            DateTime moment => Of(moment),
            DateTimeOffset instant => Of(instant),
            DateOnly day => Of((long)day.DayNumber),
            TimeOnly time => Of(time.Ticks),
            byte[] bytes => Of(bytes),
            Enum => Of(EnumValue(value)),
            _ => Of(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)),
        };

        // An enum by its value, as the integer formats store it; for the text formats equality of values is equality of names. A boxed
        // enum unboxes as its underlying type, which Enum's own IConvertible would box once more.
        private static long EnumValue(object value) => Type.GetTypeCode(value.GetType()) switch
        {
            TypeCode.SByte => (sbyte)value,
            TypeCode.Byte => (byte)value,
            TypeCode.Int16 => (short)value,
            TypeCode.UInt16 => (ushort)value,
            TypeCode.Int32 => (int)value,
            TypeCode.UInt32 => (uint)value,
            TypeCode.Int64 => (long)value,
            _ => unchecked((long)(ulong)value),
        };

        public bool SameAs(in Value other) => Kind == other.Kind && Kind switch
        {
            ValueKind.Integer => Integer == other.Integer,
            ValueKind.Real => Real == other.Real,
            ValueKind.Decimal => Number == other.Number, // by value, not scale: SQL compares numbers
            ValueKind.Guid => Guid == other.Guid,
            ValueKind.Text => string.Equals(Text, other.Text, StringComparison.Ordinal),
            ValueKind.Binary => Bytes.AsSpan().SequenceEqual(other.Bytes), // byte by byte; an empty array equals an empty array, never null
            _ => false,
        };

        public int CompareTo(in Value other) => Kind switch
        {
            ValueKind.Integer => Integer.CompareTo(other.Integer),
            ValueKind.Real => Real.CompareTo(other.Real),
            ValueKind.Decimal => Number.CompareTo(other.Number),
            ValueKind.Text => CodePointOrder(Text!, other.Text!), // Safe: a text value always has a text.
            _ => throw new InvalidOperationException(Kind.ToString()),
        };
    }

    /// <summary>
    /// Compares two strings by Unicode code point, the order of their UTF-8 bytes (SQLite <c>BINARY</c>, PostgreSQL <c>"C"</c>); it differs
    /// from <see cref="string.CompareOrdinal(string, string)"/> only where a surrogate pair meets a character from U+E000 to U+FFFF.
    /// </summary>
    internal static int CodePointOrder(string a, string b)
    {
        var length = Math.Min(a.Length, b.Length);
        for (var i = 0; i < length; i++)
        {
            if (a[i] != b[i])
                return Fixup(a[i]) - Fixup(b[i]);
        }
        return a.Length - b.Length;

        // Surrogates (D800–DFFF) code for points above FFFF, so they move above E000–FFFF.
        static int Fixup(char c) => c >= 0xD800 ? (c >= 0xE000 ? c - 0x800 : c + 0x2000) : c;
    }

    // ---- The row being evaluated ----

    /// <summary>The values of the columns a filter reads, captured once per evaluation; reused per thread, so nothing is allocated.</summary>
    private sealed class Row : ISpoRowWriter
    {
        private Value[] values = [];
        private int[]? slotColumns;

        public ISpoExecutionContext? Context { get; private set; }

        /// <summary>The object being evaluated and whether its original values are asked for: a condition over children follows its collections.</summary>
        public SPOLiteObject? Entity { get; private set; }

        public bool Original { get; private set; }

        /// <summary>The object's company, when the caller knows it (card P1.F14.6).</summary>
        public Guid? Company { get; set; }

        public void Load(FilterEvaluator evaluator, SPOLiteObject entity, ISpoExecutionContext? context, bool original)
        {
            Context = context;
            Entity = entity;
            Original = original;
            var info = evaluator.info;
            var count = info.Table.Columns.Count;
            if (values.Length < count + evaluator.paths.Length)
                values = new Value[count + evaluator.paths.Length];
            for (var i = 0; i < evaluator.paths.Length; i++)
                values[count + i] = ReadPath(evaluator.paths[i], entity, original);
            if (evaluator.columns.Length == 0)
                return;
            if (entity.SpoHasNotGranted || entity.SpoHasDelayedUnloaded)
                NotGranted(info, entity, evaluator.columns, original);
            // The generated row writer reads every slot, and the getter of one loaded without its value throws (SPO1169): such an object is read
            // column by column, only the filter's own columns, which NotGranted has just checked.
            if (evaluator.slotColumns is { } map && info.Metadata.Rows is { } rows && !entity.SpoHasNotGranted && !entity.SpoHasDelayedUnloaded)
            {
                slotColumns = map;
                rows.Write(entity, this, false);
                slotColumns = null;
            }
            else
            {
                foreach (var column in evaluator.columns)
                    values[column] = Value.From(EntityInfo.StoredOld(info.ValueOf(entity, column)));
            }
            if (!original)
                return;
            var slots = info.Slots(entity);
            foreach (var column in evaluator.columns)
            {
                var slot = slots[column];
                if (slot >= 0 && entity.SpoIsChanged(slot))
                    values[column] = Value.From(EntityInfo.StoredOld(entity.SpoOldValue(slot)));
            }
        }

        // Card P1.F18.2: a field through references follows the loaded targets only. An unloaded reference is never loaded and never
        // guessed: the evaluation throws. A missing reference reads as null; the old values of a changed reference are not known.
        private static Value ReadPath(PathRead path, SPOLiteObject entity, bool original)
        {
            object? current = entity;
            foreach (var (owner, column, association) in path.Steps)
            {
                var item = (SPOLiteObject)current!; // Safe: the loop leaves on a null target before the next step.
                if (original && owner.Slots(item)[column] is var slot and >= 0 && item.SpoIsChanged(slot))
                    throw SpoQueryNotSupportedException.ForUnloadedReference(path.Field);
                if (EntityInfo.StoredOld(owner.ValueOf(item, column)) is null)
                    return Value.Null;
                if (!association.GetIsLoaded(item))
                    throw SpoQueryNotSupportedException.ForUnloadedReference(path.Field);
                current = association.GetValue(item);
                if (current is null)
                    return Value.Null;
                // Detached snapshots and objects from another space carry no visibility guarantee for this walk.
                if (current is not SPOLiteObject loaded || loaded.SpoIsReadOnly || !ReferenceEquals(loaded.SpoOwner, entity.SpoOwner))
                    throw SpoQueryNotSupportedException.ForUnloadedReference(path.Field);
            }
            var target = (SPOLiteObject)current!; // Safe: a null target returned above.
            if (target.SpoHasNotGranted && path.Target.Slots(target)[path.Column] is var granted and >= 0 && target.SpoIsNotGranted(granted, false))
                throw new Abstractions.Exceptions.SpoFieldNotGrantedException(path.Target.Metadata.ClrName, path.Target.PropertyAt(path.Column).ClrName);
            return Value.From(EntityInfo.StoredOld(path.Target.ValueOf(target, path.Column)));
        }

        // A slot loaded without its value (field access, card P1.F10.9) is never evaluated as null or its default: the evaluation throws.
        private static void NotGranted(EntityInfo info, SPOLiteObject entity, int[] columns, bool original)
        {
            var slots = info.Slots(entity);
            foreach (var column in columns)
            {
                if (slots[column] is var slot and >= 0 && entity.SpoIsNotGranted(slot, original))
                    throw new Abstractions.Exceptions.SpoFieldNotGrantedException(info.Metadata.ClrName, info.PropertyAt(column).ClrName);
                // Card P1.F5e.1: a delayed value that was not read is neither null nor its default here, and an evaluation runs no statement: load it first.
                if (slots[column] is var delayed and >= 0 && entity.SpoIsDelayedUnloaded(delayed, original))
                    throw Abstractions.Exceptions.SpoNavigationNotLoadedException.ForDelayed(info.Metadata.ClrName, info.PropertyAt(column).ClrName);
            }
        }

        public void Clear()
        {
            Context = null;
            Entity = null;
            Original = false;
            Company = null;
            slotColumns = null;
            Array.Clear(values); // drop the strings and byte arrays, so a reused row keeps nothing alive
        }

        /// <summary>The value of a column; SPO1013 for a <see cref="DateTime"/> of kind <see cref="DateTimeKind.Unspecified"/>, as a filter value would be.</summary>
        public ref readonly Value Get(int column, string field)
        {
            ref readonly var value = ref values[column];
            if (value.Kind == ValueKind.UnspecifiedTime)
                throw SpoQueryNotSupportedException.ForUnspecifiedTime(field);
            return ref value;
        }

        public bool IsNull(int column) => values[column].IsNull;

        private void Set(int slot, in Value value)
        {
            // Safe: only called from rows.Write inside Load, while slotColumns is set.
            if ((uint)slot < (uint)slotColumns!.Length && slotColumns[slot] is var column and >= 0)
                values[column] = value;
        }

        public void WriteNull(int slot) => Set(slot, Value.Null);

        public void WriteGuid(int slot, Guid value) => Set(slot, Value.Of(value));

        public void WriteInt16(int slot, short value) => Set(slot, Value.Of((long)value));

        public void WriteInt32(int slot, int value) => Set(slot, Value.Of((long)value));

        public void WriteInt64(int slot, long value) => Set(slot, Value.Of(value));

        public void WriteDouble(int slot, double value) => Set(slot, Value.Of(value));

        public void WriteSingle(int slot, float value) => Set(slot, Value.Of((double)value));

        public void WriteDecimal(int slot, decimal value) => Set(slot, Value.Of(value));

        public void WriteBoolean(int slot, bool value) => Set(slot, Value.Of(value ? 1L : 0L));

        public void WriteByte(int slot, byte value) => Set(slot, Value.Of((long)value));

        public void WriteDateTime(int slot, DateTime value) => Set(slot, Value.Of(value));

        public void WriteDateTimeOffset(int slot, DateTimeOffset value) => Set(slot, Value.Of(value));

        public void WriteDateOnly(int slot, DateOnly value) => Set(slot, Value.Of((long)value.DayNumber));

        public void WriteTimeOnly(int slot, TimeOnly value) => Set(slot, Value.Of(value.Ticks));

        public void WriteString(int slot, string value) => Set(slot, Value.Of(value));

        public void WriteBytes(int slot, byte[] value) => Set(slot, Value.Of(value));

        public void WriteEnum<TEnum>(int slot, TEnum value)
            where TEnum : struct, Enum => Set(slot, Value.Of(EnumValue(value)));

        // The enum's value without boxing; the switch folds to one branch per enum type.
        private static long EnumValue<TEnum>(TEnum value)
            where TEnum : struct, Enum => Type.GetTypeCode(typeof(TEnum)) switch
            {
                TypeCode.SByte => Unsafe.As<TEnum, sbyte>(ref value),
                TypeCode.Byte => Unsafe.As<TEnum, byte>(ref value),
                TypeCode.Int16 => Unsafe.As<TEnum, short>(ref value),
                TypeCode.UInt16 => Unsafe.As<TEnum, ushort>(ref value),
                TypeCode.Int32 => Unsafe.As<TEnum, int>(ref value),
                TypeCode.UInt32 => Unsafe.As<TEnum, uint>(ref value),
                TypeCode.Int64 => Unsafe.As<TEnum, long>(ref value),
                _ => unchecked((long)Unsafe.As<TEnum, ulong>(ref value)),
            };
    }

    // ---- Context values ----

    /// <summary>A context value as the renderer reads it (<c>FilterRenderer</c>): null without a context, an item of another type is missing.</summary>
    private static Value Read(SpoFilterContextValue value, ISpoExecutionContext? context)
    {
        if (context is null)
            return Value.Null;
        return value.Kind switch
        {
            SpoFilterContextKind.UserId => Value.Of(context.UserId),
            SpoFilterContextKind.TenantId => Value.Of(context.TenantId),
            SpoFilterContextKind.CurrentCompanyId => Value.Of(context.CurrentCompanyId),
            // Safe: the builder gives every item value its key.
            SpoFilterContextKind.Item => context.TryGetItem<object>(value.Key!, out var item) && value.ValueType.IsInstanceOfType(item)
                ? Value.From(item)
                : Value.Null,
            _ => throw new ArgumentException(value.Kind.ToString(), nameof(value)),
        };
    }

    private static bool IsNull(SpoFilterContextValue value, ISpoExecutionContext? context) => value.Kind switch
    {
        SpoFilterContextKind.UserId => context?.UserId is null,
        SpoFilterContextKind.TenantId => context?.TenantId is null,
        SpoFilterContextKind.CurrentCompanyId => context?.CurrentCompanyId is null,
        _ => Read(value, context).IsNull,
    };

    // ---- Nodes ----

    private abstract class Node
    {
        public abstract bool Matches(Row row);
    }

    private sealed class ScalarComparison(Func<Row, Value> left, SpoComparisonOperator op, Func<Row, Value> right) : Node
    {
        public override bool Matches(Row row)
        {
            var first = left(row);
            var second = right(row);
            // A calculation can give NaN; no comparison with it answers as the database does.
            RefuseNaN(first);
            RefuseNaN(second);
            return Compare(first, op, second, collation: null);
        }
    }

    private static Value ApplyScalar(SpoScalarFunction function, SpoStorageType type, in Value value)
    {
        if (value.IsNull)
            return Value.Null;
        if (type == SpoStorageType.String)
            return function switch
            {
                SpoScalarFunction.ToUpper => Value.Of(value.Text!.ToUpperInvariant()),
                SpoScalarFunction.ToLower => Value.Of(value.Text!.ToLowerInvariant()),
                SpoScalarFunction.Length => Value.Of((long)value.Text!.Length),
                SpoScalarFunction.Trim => Value.Of(value.Text!.Trim()),
                _ => throw SpoQueryNotSupportedException.ForOperator(function.ToString()),
            };

        var date = type == SpoStorageType.DateOnly
            ? DateOnly.FromDayNumber((int)value.Integer).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
            : new DateTime(value.Integer, DateTimeKind.Utc);
        return Value.Of(function switch
        {
            SpoScalarFunction.Year => date.Year,
            SpoScalarFunction.Month => date.Month,
            SpoScalarFunction.Day => date.Day,
            SpoScalarFunction.Hour => date.Hour,
            SpoScalarFunction.Minute => date.Minute,
            SpoScalarFunction.Second => date.Second,
            SpoScalarFunction.Date => date.Date.Ticks,
            _ => throw SpoQueryNotSupportedException.ForOperator(function.ToString()),
        });
    }

    private static Value EvaluateArithmetic(SpoArithmeticOperator op, SpoStorageType type, in Value left, in Value right)
    {
        if (op == SpoArithmeticOperator.Add && type == SpoStorageType.String)
            return Value.Of(left.Text + right.Text);
        if (op == SpoArithmeticOperator.Remainder && type == SpoStorageType.Double)
            throw SpoQueryNotSupportedException.ForOperator(op.ToString());
        if (left.IsNull || right.IsNull)
            return Value.Null;
        static decimal AsDecimal(in Value value) => value.Kind == ValueKind.Decimal ? value.Number : value.Integer;
        static double AsDouble(in Value value) => value.Kind == ValueKind.Real ? value.Real : value.Integer;

        if (op is SpoArithmeticOperator.Divide or SpoArithmeticOperator.Remainder)
        {
            var zero = type switch
            {
                SpoStorageType.Decimal => AsDecimal(right) == 0,
                SpoStorageType.Double => AsDouble(right) == 0,
                _ => right.Integer == 0,
            };
            if (zero)
                throw SpoQueryNotSupportedException.ForOperator(op.ToString());
        }

        return type switch
        {
            SpoStorageType.Decimal => Value.Of(op switch
            {
                SpoArithmeticOperator.Add => AsDecimal(left) + AsDecimal(right),
                SpoArithmeticOperator.Subtract => AsDecimal(left) - AsDecimal(right),
                SpoArithmeticOperator.Multiply => AsDecimal(left) * AsDecimal(right),
                SpoArithmeticOperator.Divide => AsDecimal(left) / AsDecimal(right),
                _ => AsDecimal(left) % AsDecimal(right),
            }),
            SpoStorageType.Double => Value.Of(op switch
            {
                SpoArithmeticOperator.Add => AsDouble(left) + AsDouble(right),
                SpoArithmeticOperator.Subtract => AsDouble(left) - AsDouble(right),
                SpoArithmeticOperator.Multiply => AsDouble(left) * AsDouble(right),
                SpoArithmeticOperator.Divide => AsDouble(left) / AsDouble(right),
                _ => AsDouble(left) % AsDouble(right),
            }),
            _ => Value.Of(op switch
            {
                SpoArithmeticOperator.Add => checked(left.Integer + right.Integer),
                SpoArithmeticOperator.Subtract => checked(left.Integer - right.Integer),
                SpoArithmeticOperator.Multiply => checked(left.Integer * right.Integer),
                SpoArithmeticOperator.Divide => left.Integer / right.Integer,
                _ => left.Integer % right.Integer,
            }),
        };
    }

    private sealed class Constant(bool value) : Node
    {
        public override bool Matches(Row row) => value;
    }

    private sealed class And(Node left, Node right) : Node
    {
        public override bool Matches(Row row) => left.Matches(row) && right.Matches(row);
    }

    private sealed class Or(Node left, Node right) : Node
    {
        public override bool Matches(Row row) => left.Matches(row) || right.Matches(row);
    }

    private sealed class Not(Node operand) : Node
    {
        public override bool Matches(Row row) => !operand.Matches(row);
    }

    /// <summary>
    /// Card P1.F18.11: a condition over the children of a <b>loaded</b> collection, evaluated with the child filter's own evaluator. It never
    /// loads: an unloaded collection (and the original values of one, which are not known) is the typed error, never a guess. A soft-deleted
    /// child is no child, as in SQL.
    /// </summary>
    private sealed class CollectionCondition(string name, AssociationMetadata collection, EntityInfo child, FilterEvaluator? inner, SpoCollectionKind kind,
        SpoComparisonOperator op, int count) : Node
    {
        public override bool Matches(Row row)
        {
            var owner = row.Entity!; // Safe: set by Load before any node runs.
            if (row.Original || !collection.GetIsLoaded(owner))
                throw SpoQueryNotSupportedException.ForUnloadedReference(name);
            var matching = 0;
            var violating = false;
            foreach (var item in (System.Collections.IEnumerable)collection.GetValue(owner)!)
            {
                var entity = (SPOLiteObject)item;
                if (child.HasSoftDelete && entity.SpoHasSystemFields && entity.SystemIsDeleted)
                    continue;
                var holds = inner is null || inner.Matches(entity, row.Context);
                if (holds)
                    matching++;
                else
                    violating = true;
            }
            return kind switch
            {
                SpoCollectionKind.Any => matching > 0,
                SpoCollectionKind.All => !violating,
                _ => Compare(matching, op, count),
            };
        }

        private static bool Compare(int left, SpoComparisonOperator op, int right) => op switch
        {
            SpoComparisonOperator.Equal => left == right,
            SpoComparisonOperator.NotEqual => left != right,
            SpoComparisonOperator.LessThan => left < right,
            SpoComparisonOperator.LessThanOrEqual => left <= right,
            SpoComparisonOperator.GreaterThan => left > right,
            _ => left >= right,
        };
    }

    /// <summary>
    /// Card P1.F18.25: the object is an object of the subtype and the subtype's condition holds on it, read with the evaluator of the object's own class
    /// (one per class, made once), as the SQL probe reads the row through the subtype's columns. Paths are not read inside, as the probe has no joins.
    /// </summary>
    private sealed class SubtypeCondition(Type subtype, EntityInfo target, SpoFilter? condition, Func<Type, EntityInfo?> findEntity) : Node
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Type, FilterEvaluator> evaluators = new();

        public override bool Matches(Row row)
        {
            var entity = row.Entity!; // Safe: set by Load before any node runs.
            if (!subtype.IsInstanceOfType(entity))
                return false;
            if (condition is null)
                return true;
            var evaluator = evaluators.GetOrAdd(entity.GetType(), static (type, state) =>
                new FilterEvaluator(state.Condition, state.FindEntity(type) is { Levels: not null } concrete
                    && string.Equals(concrete.Identity, state.Target.Identity, StringComparison.Ordinal) ? concrete : state.Target, null),
                (Condition: condition, FindEntity: findEntity, Target: target));
            return evaluator.Matches(entity, row.Context, row.Original, row.Company);
        }
    }

    private sealed class NullCheck(int column, bool isNull) : Node
    {
        public override bool Matches(Row row) => row.IsNull(column) == isNull;
    }

    /// <summary>A field compared with a constant, already coerced to the column's stored type when the evaluator was made.</summary>
    private sealed class Comparison(int column, string field, SpoComparisonOperator op, Value constant, TextCollation? collation) : Node
    {
        public override bool Matches(Row row) => Compare(row.Get(column, field), op, constant, collation);
    }

    /// <summary>Two fields of the object compared, with C# null semantics made two-valued (card P1.F18.1).</summary>
    private sealed class ColumnComparison(int column, string field, SpoComparisonOperator op, int other, string otherField) : Node
    {
        public override bool Matches(Row row)
        {
            var left = row.Get(column, field);
            return Compare(left, op, row.Get(other, otherField), null);
        }
    }

    /// <summary>A field compared with a context value, checked as the renderer checks it when the filter is used.</summary>
    private sealed class ContextComparison(int column, string field, SpoComparisonOperator op, SpoFilterContextValue value, SchemaColumn schema) : Node
    {
        private readonly TextCollation? collation = CollationOf(schema);

        public override bool Matches(Row row) => Compare(row.Get(column, field), op, Operand(row.Context), collation);

        private Value Operand(ISpoExecutionContext? context)
        {
            if (value.Kind != SpoFilterContextKind.Item)
                return Read(value, context);
            // Safe: the builder gives every item value its key.
            if (context is null || !context.TryGetItem<object>(value.Key!, out var item) || !value.ValueType.IsInstanceOfType(item))
                return Value.Null;
            // The checks of QueryTranslator.ComparisonValue for a value read now; the item is already boxed, so nothing is allocated.
            if (item is DateTime { Kind: DateTimeKind.Unspecified })
                throw SpoQueryNotSupportedException.ForUnspecifiedTime(field);
            // UTC text and instants hold whole microseconds (D-50, D-52); a time zone offset is whole minutes, so local ticks tell the same.
            var subMicrosecond = item switch
            {
                DateTime moment => schema.StorageType == SpoStorageType.DateTime && schema.DateTimeFormat == SpoDateTimeFormat.TextUtc
                    && moment.Ticks % TimeSpan.TicksPerMicrosecond != 0,
                DateTimeOffset instant => instant.Ticks % TimeSpan.TicksPerMicrosecond != 0,
                _ => false,
            };
            if (subMicrosecond)
                throw SpoQueryNotSupportedException.ForValue(schema.Name);
            if (item is double number)
                RefuseNaN(number);
            if (item is decimal && schema.StorageType == SpoStorageType.Decimal)
                QueryTranslator.DeclaredSizeConstant(schema, item);
            return Value.From(item);
        }
    }

    /// <summary>An ordinal, case-sensitive match; a null field or a missing context text matches nothing.</summary>
    private sealed class StringMatch(int column, string field, SpoStringMatchKind kind, string? constant, SpoFilterContextValue? value) : Node
    {
        public override bool Matches(Row row)
        {
            var text = value is null ? constant : Read(value, row.Context).Text;
            ref readonly var stored = ref row.Get(column, field);
            if (text is null || stored.Text is not { } target)
                return false;
            return kind switch
            {
                SpoStringMatchKind.StartsWith => target.StartsWith(text, StringComparison.Ordinal),
                SpoStringMatchKind.EndsWith => target.EndsWith(text, StringComparison.Ordinal),
                _ => target.Contains(text, StringComparison.Ordinal),
            };
        }
    }

    /// <summary>A field in a constant set; a null field is in no set (the null member of a lambda's set is a separate null check).</summary>
    private sealed class InSet(int column, string field, Value[] set, TextCollation? collation) : Node
    {
        public override bool Matches(Row row)
        {
            ref readonly var stored = ref row.Get(column, field);
            if (stored.IsNull)
                return false;
            foreach (ref readonly var item in set.AsSpan())
            {
                if (collation is null ? stored.SameAs(item) : item.Kind == ValueKind.Text && collation.Compare(stored.Text, item.Text) == 0)
                    return true;
            }
            return false;
        }
    }

    /// <summary>A field in a context set: the active companies (a <see cref="Guid"/> field) or the roles (a text field); empty matches nothing.</summary>
    private sealed class InContextSet(int column, string field, SpoFilterContextKind kind, TextCollation? collation) : Node
    {
        public override bool Matches(Row row)
        {
            ref readonly var stored = ref row.Get(column, field);
            if (stored.IsNull || row.Context is not { } context)
                return false;
            return kind == SpoFilterContextKind.ActiveCompanyIds
                ? stored.Kind == ValueKind.Guid && context.ActiveCompanyIds.Contains(stored.Guid)
                : stored.Text is { } text && (collation is null ? context.Roles.Contains(text) : HasRole(context.Roles, text, collation));
        }
    }

    // A static method, so the evaluation without a collation allocates no closure.
    private static bool HasRole(IReadOnlySet<string> roles, string text, TextCollation collation)
    {
        foreach (var role in roles)
            if (collation.Compare(role, text) == 0)
                return true;
        return false;
    }

    // Card P1.F14.6: an object whose company is not known matches no company group (fail closed).
    private sealed class CompanyMembership(HashSet<Guid> companies) : Node
    {
        public override bool Matches(Row row) => row.Company is { } company && companies.Contains(company);
    }

    private sealed class ContextNullCheck(SpoFilterContextValue value, bool isNull) : Node
    {
        public override bool Matches(Row row) => IsNull(value, row.Context) == isNull;
    }

    private sealed class ContextContains(SpoFilterContextKind kind, object item) : Node
    {
        public override bool Matches(Row row) => kind == SpoFilterContextKind.ActiveCompanyIds
            ? item is Guid company && (row.Context?.ActiveCompanyIds.Contains(company) ?? false)
            : item is string role && (row.Context?.Roles.Contains(role) ?? false);
    }

    // No database compares NaN as C# does, and some refuse it (SPO1013): the predicate in memory refuses it, wherever it comes from.
    private static void RefuseNaN(double number)
    {
        if (double.IsNaN(number))
            throw SpoQueryNotSupportedException.ForNaN();
    }

    private static void RefuseNaN(in Value value)
    {
        if (value.Kind == ValueKind.Real)
            RefuseNaN(value.Real);
    }

    /// <summary>C# null semantics made two-valued, as the renderer writes them (D-46).</summary>
    private static bool Compare(in Value field, SpoComparisonOperator op, in Value value, TextCollation? collation)
    {
        if (value.IsNull)
            return op switch
            {
                SpoComparisonOperator.Equal => field.IsNull,
                SpoComparisonOperator.NotEqual => !field.IsNull,
                _ => false,
            };
        if (field.IsNull)
            return op == SpoComparisonOperator.NotEqual;
        // D-154: a collated text column compares as the database compares it, with the same function.
        if (collation is not null && field.Kind == ValueKind.Text && value.Kind == ValueKind.Text)
        {
            var order = collation.Compare(field.Text, value.Text);
            return op switch
            {
                SpoComparisonOperator.Equal => order == 0,
                SpoComparisonOperator.NotEqual => order != 0,
                SpoComparisonOperator.LessThan => order < 0,
                SpoComparisonOperator.LessThanOrEqual => order <= 0,
                SpoComparisonOperator.GreaterThan => order > 0,
                _ => order >= 0,
            };
        }
        return op switch
        {
            SpoComparisonOperator.Equal => field.SameAs(value),
            SpoComparisonOperator.NotEqual => !field.SameAs(value),
            SpoComparisonOperator.LessThan => field.CompareTo(value) < 0,
            SpoComparisonOperator.LessThanOrEqual => field.CompareTo(value) <= 0,
            SpoComparisonOperator.GreaterThan => field.CompareTo(value) > 0,
            _ => field.CompareTo(value) >= 0,
        };
    }

    /// <summary>The FrankenSPO collation of a text column (D-154), or null; activation resolved every declared one.</summary>
    private static TextCollation? CollationOf(SchemaColumn column) =>
        column is { StorageType: SpoStorageType.String, Collation: { } name } ? TextCollation.TryResolve(name, column.CollationIgnoresCase, invariantGlobalization: false) : null;

    // ---- Building the evaluation tree ----

    /// <summary>Resolves fields and coerces constants once, with the refusals of the renderer that do not depend on the provider.</summary>
    private sealed class Builder(EntityInfo info, SortedSet<int> read, List<PathRead> paths, Func<Type, EntityInfo?>? findEntity)
    {
        private Node Collection(SpoFilterCollection node)
        {
            if (node.AggregateField is not null)
                throw SpoQueryNotSupportedException.ForOperator(node.Collection);
            ReadsCollection = true;
            var collection = CollectionConditions.CollectionOf(info, node.Collection) ?? throw SpoQueryNotSupportedException.ForOperator(node.Collection);
            var child = CollectionConditions.ChildOf(collection, findEntity);
            var inner = node.Inner is null ? null : new FilterEvaluator(new SpoFilter(collection.TargetClrType, node.Inner), child, findEntity);
            if (node.Kind == SpoCollectionKind.All && inner is null)
                return new Constant(true);
            return new CollectionCondition(node.Collection, collection, child, inner, node.Kind, node.CountOperator, node.CountValue);
        }

        // Card P1.F18.25: the class the SQL probe names, refused alike; the condition is evaluated on the object as an object of that class.
        private SubtypeCondition Subtype(SpoFilterSubtype node)
        {
            var target = SubtypeConditions.TargetOf(info, node.Subtype, findEntity);
            SubtypeConditions.CheckInner(node.Inner);
            return new SubtypeCondition(node.Subtype, target, node.Inner is null ? null : new SpoFilter(node.Subtype, node.Inner), findEntity!); // Safe: TargetOf needs it
        }

        public Node Node(SpoFilterNode node) => node switch
        {
            SpoFilterConstant c => new Constant(c.Value),
            SpoFilterAnd a => new And(Node(a.Left), Node(a.Right)),
            SpoFilterOr o => new Or(Node(o.Left), Node(o.Right)),
            SpoFilterNot n => new Not(Node(n.Operand)),
            SpoFilterCollection c => Collection(c),
            SpoFilterSubtype t => Subtype(t),
            SpoFilterNullCheck n => new NullCheck(Column(n.Field).Index, n.IsNull),
            SpoFilterAlias a => Node(AliasNodes.Expand(info, a.Name)),
            SpoFilterComparison c => Comparison(c),
            SpoFilterScalarComparison c => new ScalarComparison(ScalarOperand(c.Left), c.Operator, ScalarOperand(c.Right)),
            SpoFilterColumnComparison c => ColumnComparison(c),
            SpoFilterStringMatch s => StringMatch(s),
            SpoFilterIn i => Membership(i),
            SpoFilterContextNullCheck n => new ContextNullCheck(n.Value, n.IsNull),
            SpoFilterContextContains c => new ContextContains(c.Set.Kind, c.Item),
            SpoFilterCompanyIn c => CompanyIn(c),
            _ => throw new ArgumentException(node.GetType().Name, nameof(node)),
        };

        /// <summary>Whether the tree names the row's company (card P1.F14.6), which the caller then passes to <see cref="Matches"/>.</summary>
        public bool ReadsCompany { get; private set; }

        public bool ReadsCollection { get; private set; }

        private CompanyMembership CompanyIn(SpoFilterCompanyIn node)
        {
            if (info.Table.CompanyColumn is null)
                throw SpoQueryNotSupportedException.ForOperator("Company");
            ReadsCompany = true;
            return new CompanyMembership([.. node.Companies]);
        }

        private Node Comparison(SpoFilterComparison comparison)
        {
            var (index, column, isEnum) = Column(comparison.Field);
            if (column.EnumFormat.IsText() && comparison.Operator is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual))
                throw SpoQueryNotSupportedException.ForColumn(comparison.Field, "enum");
            // Bytes have no order in SQL on any provider, so none in memory (D-153).
            if (column.StorageType == SpoStorageType.Binary && comparison.Operator is not (SpoComparisonOperator.Equal or SpoComparisonOperator.NotEqual))
                throw SpoQueryNotSupportedException.ForColumn(comparison.Field, "byte[]");
            if (comparison.Value is SpoFilterLiteral { Value: var raw }
                && NumericComparisons.Rewrite(comparison.Field, NumericComparisons.IntegerType(column, isEnum), comparison.Operator, raw) is { } rewritten)
                return Node(rewritten);
            if (comparison.Value is SpoFilterLiteral { Value: double number })
                RefuseNaN(number);
            return comparison.Value switch
            {
                SpoFilterLiteral literal => new Comparison(index, comparison.Field, comparison.Operator,
                    Value.From(QueryTranslator.ComparisonValue(column, isEnum, literal.Value)), CollationOf(column)),
                SpoFilterContextValue named => new ContextComparison(index, comparison.Field, comparison.Operator, named, column),
                _ => throw new ArgumentException(comparison.Value.GetType().Name, nameof(comparison)),
            };
        }

        private Func<Row, Value> ScalarOperand(SpoValueExpression expression)
        {
            switch (expression)
            {
                case SpoColumnValueExpression field when info.FindColumn(field.Column) >= 0:
                {
                    var (index, column, isEnum) = Column(field.Column);
                    if (info.IsProtectedColumn(index))
                        throw SpoQueryNotSupportedException.ForProtected(field.Column);
                    if (isEnum || field.StorageType != column.StorageType)
                        throw SpoQueryNotSupportedException.ForColumn(field.Column, QueryTranslator.TypeName(column));
                    return row => row.Get(index, field.Column);
                }
                case SpoConstantValueExpression constant:
                {
                    // Refused here too: a NaN added to a missing value gives no NaN, and SQL refuses the constant whatever the row holds.
                    if (constant.Value is double number)
                        RefuseNaN(number);
                    var value = Value.From(constant.Value);
                    return _ => value;
                }
                case SpoCoalesceValueExpression coalesce:
                {
                    var first = ScalarOperand(coalesce.Left);
                    var fallback = ScalarOperand(coalesce.Right);
                    return row => first(row) is { IsNull: false } value ? value : fallback(row);
                }
                case SpoRegisteredFunctionOperand:
                    throw SpoQueryNotSupportedException.ForOperator("registered scalar function");
                case SpoCollectionValueExpression { Kind: SpoCollectionKind.Registered }:
                    throw SpoQueryNotSupportedException.ForOperator("registered child aggregate");
                case SpoArithmeticValueExpression arithmetic:
                {
                    var left = ScalarOperand(arithmetic.Left);
                    var right = ScalarOperand(arithmetic.Right);
                    return row => EvaluateArithmetic(arithmetic.Operator, arithmetic.StorageType, left(row), right(row));
                }
                case SpoFunctionValueExpression function:
                {
                    var input = ScalarOperand(function.Operand);
                    return row => ApplyScalar(function.Function, function.Operand.StorageType, input(row));
                }
                default:
                    throw SpoQueryNotSupportedException.ForOperator("scalar operand");
            }
        }

        private Node ColumnComparison(SpoFilterColumnComparison comparison)
        {
            var (left, leftColumn, _) = Column(comparison.Field);
            var (right, rightColumn, _) = Column(comparison.Other);
            // The provider-neutral checks of the renderer: the same stored form, an order only where SQL has one.
            QueryTranslator.CheckColumnPair(leftColumn, rightColumn, comparison.Operator);
            return new ColumnComparison(left, comparison.Field, comparison.Operator, right, comparison.Other);
        }

        private Node StringMatch(SpoFilterStringMatch match)
        {
            var (index, column, _) = Column(match.Field);
            if (column.StorageType != SpoStorageType.String || column.EnumFormat.IsText())
                throw SpoQueryNotSupportedException.ForOperator(match.Kind.ToString());
            return match.Text switch
            {
                SpoFilterLiteral literal => new StringMatch(index, match.Field, match.Kind, literal.Value as string, null),
                SpoFilterContextValue value => new StringMatch(index, match.Field, match.Kind, null, value),
                _ => new Constant(false),
            };
        }

        // No database compares NaN as C# does, and some refuse it (SPO1013): the predicate in memory refuses it, alone and in a list.
        private static void RefuseNaN(double number)
        {
            if (double.IsNaN(number))
                throw SpoQueryNotSupportedException.ForNaN();
        }

        private Node Membership(SpoFilterIn membership)
        {
            var (index, column, isEnum) = Column(membership.Field);
            if (membership.Set is SpoFilterLiteralSet literals)
            {
                var integerType = NumericComparisons.IntegerType(column, isEnum);
                if (NumericComparisons.NeedsMembershipRewrite(integerType, literals.Values))
                {
                    var exact = new List<object>();
                    foreach (var value in literals.Values)
                        if (NumericComparisons.TryMember(membership.Field, integerType, value, out var member))
                            exact.Add(member);
                    return exact.Count == 0 ? Node(NumericComparisons.Constant(membership.Field, false))
                        : Node(new SpoFilterIn(membership.Field, FilterValues.Set(exact)));
                }
            }
            if (membership.Set is SpoFilterLiteralSet members)
                foreach (var member in members.Values)
                    if (member is double number)
                        RefuseNaN(number);
            return membership.Set switch
            {
                SpoFilterLiteralSet set => set.Values.Count == 0
                    ? new Constant(false)
                    : new InSet(index, membership.Field, [.. set.Values.Select(v => Value.From(QueryTranslator.ComparisonValue(column, isEnum, v)))], CollationOf(column)),
                SpoFilterContextValue { Kind: SpoFilterContextKind.ActiveCompanyIds or SpoFilterContextKind.Roles } value
                    => new InContextSet(index, membership.Field, value.Kind, CollationOf(column)),
                _ => throw new ArgumentException(membership.Set.GetType().Name, nameof(membership)),
            };
        }

        private (int Index, SchemaColumn Column, bool IsEnum) Column(string field)
        {
            // A field without a column here (a switched-off system column, a field of another class) cannot be filtered.
            var index = info.FindColumn(field);
            if (index < 0 && findEntity is not null && field.LastIndexOf('.') is > 0 and var dot)
                return PathColumn(field, field[..dot].Split('.'), field[(dot + 1)..]);
            if (index < 0)
                throw SpoQueryNotSupportedException.ForOperator(field);
            read.Add(index);
            return (index, info.Table.Columns[index], info.PropertyAt(index).EnumUnderlyingType is not null);
        }

        // Card P1.F18.2: the same checks as the SQL rendering (ReferencePaths); the value is read from the loaded targets.
        private (int Index, SchemaColumn Column, bool IsEnum) PathColumn(string field, string[] references, string member)
        {
            var (column, property) = ReferencePaths.Resolve(info, references, member, findEntity, []);
            var at = paths.FindIndex(p => p.Field == field);
            if (at < 0)
            {
                var steps = new List<(EntityInfo, int, AssociationMetadata)>();
                var current = info;
                foreach (var name in references)
                {
                    var reference = current.FindColumn(name);
                    var association = current.Metadata.Associations.FirstOrDefault(a => a.Name == name && a.Kind == AssociationKind.Reference)
                        ?? throw SpoQueryNotSupportedException.ForOperator(member);
                    steps.Add((current, reference, association));
                    current = findEntity!(current.PropertyAt(reference).ReferencedType!)!; // Safe: ReferencePaths.Resolve checked every step.
                }
                at = paths.Count;
                paths.Add(new PathRead(field, [.. steps], current, current.FindColumn(member)));
            }
            return (info.Table.Columns.Count + at, column, property?.EnumUnderlyingType is not null);
        }
    }
}
