using System.Globalization;
using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>Compares catalog-bound columns with LINQ to Objects over their documented values.</summary>
public abstract class ExistingColumnParityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Table = "ExistingParityRow";
    private const int RowCount = 8;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private sealed record Shape(string Number, string Wide, string Flag, string Label, string Stamp, string Amount, string Token);

    private static IEnumerable<Shape> Shapes(string provider) => provider switch
    {
        "SQLite" =>
        [
            new("INTEGER", "INTEGER", "INTEGER", "TEXT", "TEXT", "INTEGER", "BLOB"),
            new("INTEGER", "INTEGER", "INTEGER", "TEXT", "TEXT", "TEXT", "BLOB"),
        ],
        "PostgreSQL" =>
        [
            new("smallint", "smallint", "smallint", "char(8)", "timestamp without time zone", "numeric(12,2)", "char(36)"),
            new("integer", "integer", "integer", "varchar(8)", "timestamp with time zone", "numeric(14,4)", "text"),
            new("bigint", "bigint", "boolean", "text", "timestamp without time zone", "numeric(12,2)", "uuid"),
        ],
        "SQL Server" =>
        [
            new("smallint", "smallint", "tinyint", "nchar(8)", "datetimeoffset(7)", "decimal(12,2)", "nchar(36)"),
            new("int", "int", "smallint", "nvarchar(8)", "datetime", "numeric(12,2)", "nvarchar(36)"),
            new("bigint", "bigint", "int", "nvarchar(max)", "datetime2(7)", "decimal(14,4)", "uniqueidentifier"),
            new("int", "int", "bit", "nvarchar(8)", "datetime2(6)", "decimal(12,2)", "nvarchar(36)"),
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    /// <summary>Reads raw seeds, checks queries and then changes the values through a tracked commit.</summary>
    [ConformanceFact]
    public void CatalogBoundValuesReadWriteAndQueryLikeTheirLogicalValues()
    {
        var provider = NewProvider();
        var queried = new HashSet<(string Name, string Type)>();
        foreach (var shape in Shapes(provider.Name))
        {
            var columns = Columns(shape);
            var names = string.Join(", ", columns.Select(c => Quote(c.Name)));
            var declarations = string.Join(", ", columns.Select(c => $"{Quote(c.Name)} {c.Type} {(c.Optional ? "NULL" : "NOT NULL")}"));
            Db.Execute($"""CREATE TABLE "{Table}" ("Id" integer NOT NULL PRIMARY KEY, {declarations}, "Copy" integer NOT NULL)""");
            var tuples = Enumerable.Range(0, RowCount).Select(i => $"({i + 1}, {string.Join(", ", columns.Select(c => c.Seed(i)))}, 0)");
            Db.Execute($"""INSERT INTO "{Table}" ("Id", {names}, "Copy") VALUES {string.Join(", ", tuples)}""");
            var model = new SpoModelBuilder().AddModule<ExistingParityModule>().UseSchemaMode(SpoSchemaMode.CheckOnly)
                .UseStorageFormats(new SpoStorageFormats { Decimal = shape.Amount == "INTEGER" ? SpoDecimalFormat.ScaledInteger : SpoDecimalFormat.Text })
                .Build(NewProvider());
            var rawColumns = string.Join(", ", columns.Select(c => c.Type == "timestamp with time zone"
                ? $"{Quote(c.Name)} AT TIME ZONE 'UTC'" : Quote(c.Name)));
            CheckValues(model, columns, rawColumns, shape.Number is "smallint" or "INTEGER", queried);
            Db.Execute($"DROP TABLE {Quote(Table)}");
        }
    }

    /// <summary>Two spellings of one moment in an existing column are one group key, one distinct value and one smallest value.</summary>
    [ConformanceFact]
    public void OneMomentWrittenInTwoWaysIsOneValue()
    {
        var provider = NewProvider().Name;
        var (type, first, second) = provider switch
        {
            "SQLite" => ("TEXT", "2000-01-01 00:00:00", "2000-01-01T00:00:00.000Z"),
            "PostgreSQL" => ("timestamp with time zone", "2000-01-01 00:00:00+00", "2000-01-01 02:00:00+02"),
            _ => ("datetimeoffset(7)", "2000-01-01T00:00:00+00:00", "1999-12-31T20:00:00-04:00"),
        };
        var shape = Shapes(provider).First(s => s.Stamp == type);
        var columns = Columns(shape);
        var declarations = string.Join(", ", columns.Select(c => $"{Quote(c.Name)} {c.Type} {(c.Optional ? "NULL" : "NOT NULL")}"));
        Db.Execute($"""CREATE TABLE "{Table}" ("Id" integer NOT NULL PRIMARY KEY, {declarations}, "Copy" integer NOT NULL)""");
        var tuples = Enumerable.Range(0, RowCount).Select(i => $"({i + 1}, {string.Join(", ", columns.Select(c => c.Seed(i)))}, 0)");
        Db.Execute($"""INSERT INTO "{Table}" ("Id", {string.Join(", ", columns.Select(c => Quote(c.Name)))}, "Copy") VALUES {string.Join(", ", tuples)}""");
        Db.Execute($"""
            UPDATE "{Table}" SET "Stamp" = CASE WHEN "Id" <= 2 THEN {TextLiteral(first)} WHEN "Id" <= 4 THEN {TextLiteral(second)}
                ELSE {TextLiteral(provider == "SQLite" ? "2001-01-01T00:00:00Z" : "2001-01-01T00:00:00+00:00")} END, "MaybeStamp" = NULL
            """.Replace("THEN '", $"THEN {(provider == "PostgreSQL" ? "timestamptz " : "")}'", StringComparison.Ordinal)
            .Replace("ELSE '", $"ELSE {(provider == "PostgreSQL" ? "timestamptz " : "")}'", StringComparison.Ordinal));
        using var space = Open(new SpoModelBuilder().AddModule<ExistingParityModule>().UseSchemaMode(SpoSchemaMode.CheckOnly)
            .UseStorageFormats(new SpoStorageFormats { Decimal = shape.Amount == "INTEGER" ? SpoDecimalFormat.ScaledInteger : SpoDecimalFormat.Text })
            .Build(NewProvider()));
        var rows = space.Query<ExistingParityRow>();
        var later = Epoch.AddYears(1);

        Assert.Equal([(Epoch, 4), (later, 4)],
            rows.GroupBy(x => x.Stamp).Select(g => new { g.Key, Count = g.Count() }).ToList().Select(g => (g.Key, g.Count)).Order());
        Assert.Equal([(Epoch, 4)],
            rows.GroupBy(x => x.Stamp).Where(g => g.Key < later).Select(g => new { g.Key, Count = g.Count() }).ToList().Select(g => (g.Key, g.Count)));
        Assert.Equal([later, Epoch],
            rows.GroupBy(x => x.Stamp).OrderByDescending(g => g.Key).Select(g => new { g.Key, Count = g.Count() }).ToList().Select(g => g.Key));
        Assert.Equal([(Epoch, 4, Epoch), (later, 4, later)],
            rows.GroupBy(x => x.Stamp.Date).Select(g => new { g.Key, Count = g.Count(), First = g.Min(x => x.Stamp) }).ToList()
                .Select(g => (g.Key, g.Count, g.First)).Order());
        Assert.Equal([(Epoch, Epoch, 4), (later, later, 4)],
            rows.GroupBy(x => new { x.Stamp, Day = x.Stamp.Date }).Select(g => new { g.Key.Stamp, g.Key.Day, Count = g.Count() }).ToList()
                .Select(g => (g.Stamp, g.Day, g.Count)).Order());
        var ends = rows.GroupBy(x => x.Copy).Where(g => g.Min(x => x.Stamp) < later)
            .Select(g => new { g.Key, First = g.Min(x => x.Stamp), Last = g.Max(x => x.Stamp), None = g.Max(x => x.MaybeStamp) }).ToList();
        var end = Assert.Single(ends);
        Assert.Equal((Epoch, later, (DateTime?)null), (end.First, end.Last, end.None));
        Assert.Equal([Epoch, later], rows.Select(x => x.Stamp).Distinct().ToList().Order());
        Assert.Equal(2, rows.Select(x => x.Stamp).Distinct().Count());
        Assert.Null(Assert.Single(rows.Select(x => x.MaybeStamp).Distinct().ToList()));
    }

    /// <summary>A sum may need more digits than the column declares for one value; only the values are held to the declared size.</summary>
    [ConformanceFact]
    public void ASumOverAGroupMayBeLargerThanTheColumn()
    {
        var shape = Shapes(NewProvider().Name).First(s => s.Amount != "TEXT");
        var columns = Columns(shape);
        var declarations = string.Join(", ", columns.Select(c => $"{Quote(c.Name)} {c.Type} {(c.Optional ? "NULL" : "NOT NULL")}"));
        Db.Execute($"""CREATE TABLE "{Table}" ("Id" integer NOT NULL PRIMARY KEY, {declarations}, "Copy" integer NOT NULL)""");
        var tuples = Enumerable.Range(0, RowCount).Select(i => $"({i + 1}, {string.Join(", ", columns.Select(c => c.Seed(i)))}, 0)");
        Db.Execute($"""INSERT INTO "{Table}" ("Id", {string.Join(", ", columns.Select(c => Quote(c.Name)))}, "Copy") VALUES {string.Join(", ", tuples)}""");
        const decimal largest = 9_999_999_999.99m;
        Db.Execute($"""UPDATE "{Table}" SET "Amount" = {(shape.Amount == "INTEGER" ? NumberLiteral((long)(largest * 100m)) : NumberLiteral(largest))}, "MaybeAmount" = NULL""");
        using var space = Open(new SpoModelBuilder().AddModule<ExistingParityModule>().UseSchemaMode(SpoSchemaMode.CheckOnly)
            .UseStorageFormats(new SpoStorageFormats { Decimal = shape.Amount == "INTEGER" ? SpoDecimalFormat.ScaledInteger : SpoDecimalFormat.Text })
            .Build(NewProvider()));
        var rows = space.Query<ExistingParityRow>();

        var total = Assert.Single(rows.GroupBy(x => x.Copy)
            .Select(g => new { Sum = g.Sum(x => x.Amount), None = g.Sum(x => x.MaybeAmount), Mean = g.Average(x => x.Amount), Most = g.Max(x => x.Amount) }).ToList());

        Assert.Equal((RowCount * largest, 0m, largest, largest), (total.Sum, total.None ?? 0m, total.Mean, total.Most));
        Assert.Equal(RowCount * largest, rows.Sum(x => x.Amount));
        Assert.Single(rows.GroupBy(x => x.Copy).Where(g => g.Sum(x => x.Amount) > largest).Select(g => g.Key).ToList());

        var expectedDays = rows.Select(x => x.Stamp).ToList()
            .GroupBy(stamp => stamp.Date).Select(g => (Day: g.Key, Total: g.Count() * largest, Mean: largest)).Order();
        var byDay = rows.GroupBy(x => x.Stamp.Date)
            .Select(g => new { Day = g.Key, Total = g.Sum(x => x.Amount), Mean = g.Average(x => x.Amount) })
            .ToList().Select(g => (g.Day, g.Total, g.Mean)).Order();
        Assert.Equal(expectedDays, byDay);
    }

    private static string[] UnconstrainedTypes(string provider) => provider == "PostgreSQL" ? ["numeric"] : [];

    /// <summary>Uses the physical unconstrained numeric form without imposing a model scale.</summary>
    [ConformanceFact]
    public void CatalogNumericWithoutPrecisionKeepsTheValue()
    {
        foreach (var type in UnconstrainedTypes(NewProvider().Name))
        {
            const decimal wide = 1000000000000000000.01234567m;
            const decimal tiny = -0.0000000000000000000000000001m;
            const decimal zero = 0m;
            (decimal Amount, decimal? MaybeAmount)[] before = [(tiny, null), (zero, tiny), (wide, wide)];
            Db.Execute($"""
                CREATE TABLE "ExistingParityNumeric" ("Id" integer NOT NULL PRIMARY KEY,
                    "Amount" {type} NOT NULL, "MaybeAmount" {type} NULL)
                """);
            Db.Execute($"""
                INSERT INTO "ExistingParityNumeric" ("Id", "Amount", "MaybeAmount")
                VALUES (1, {NumberLiteral(tiny)}, NULL), (2, 0, {NumberLiteral(tiny)}), (3, {NumberLiteral(wide)}, {NumberLiteral(wide)})
                """);
            var model = new SpoModelBuilder().AddModule<ExistingParityNumericModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
            (decimal Amount, decimal? MaybeAmount)[] written = [(wide, tiny), (tiny, zero), (zero, null)];
            using (var space = Open(model))
            {
                var query = space.Query<ExistingParityNumeric>();
                var entities = query.OrderBy(x => x.Id).ToList();
                Assert.Equal(before, entities.Select(x => (x.Amount, x.MaybeAmount)));
                Assert.Equal(before.Select(x => x.MaybeAmount), query.OrderBy(x => x.Id).Select(x => x.MaybeAmount).ToList());
                Assert.Equal(before.Where(x => x.Amount < wide).Select(x => x.Amount),
                    query.Where(x => x.Amount < wide).OrderBy(x => x.Amount).Select(x => x.Amount).ToList());
                Assert.Equal(before.Max(x => x.Amount), query.Max(x => x.Amount));
                Assert.Equal(before.Take(2).Sum(x => x.MaybeAmount), query.Where(x => x.Id <= 2).Sum(x => x.MaybeAmount));
                for (var i = 0; i < entities.Count; i++)
                    (entities[i].Amount, entities[i].MaybeAmount) = written[i];
                space.CommitChanges();
            }
            var stored = Db.Rows("""SELECT "Amount", "MaybeAmount" FROM "ExistingParityNumeric" ORDER BY "Id" """);
            Assert.Equal(written, stored.Select(x => (Assert.IsType<decimal>(x[0]), (decimal?)x[1])));
            using var read = Open(model);
            Assert.Equal(written, read.Query<ExistingParityNumeric>().OrderBy(x => x.Id).ToList().Select(x => (x.Amount, x.MaybeAmount)));
        }
    }

    /// <summary>Loads, refreshes, follows and deletes entities identified by their existing physical keys.</summary>
    [ConformanceFact]
    public void ExistingPhysicalKeysSurviveTheObjectLifecycle()
    {
        var (guidType, textType, intType, nativeGuid) = NewProvider().Name switch
        {
            "PostgreSQL" => ("char(36)", "char(8)", "smallint", false),
            "SQL Server" => ("nvarchar(36)", "nchar(8)", "smallint", false),
            _ => ("BLOB", "TEXT", "INTEGER", true),
        };
        var guid = new Guid("88776655-4433-4211-aabb-ccddeeff0102");
        const string text = "key";
        const int number = -32768;
        var guidSql = nativeGuid ? Db.GuidLiteral(guid) : TextLiteral(guid.ToString("D"));
        foreach (var (table, type, key) in new[]
        {
            (nameof(ExistingGuidKey), guidType, guidSql),
            (nameof(ExistingParityTextKey), textType, TextLiteral(text)),
            (nameof(ExistingIntKey), intType, NumberLiteral(number)),
        })
        {
            Db.Execute($"""CREATE TABLE "{table}" ("Id" {type} NOT NULL PRIMARY KEY, "Count" integer NOT NULL)""");
            Db.Execute($"""INSERT INTO "{table}" ("Id", "Count") VALUES ({key}, 1)""");
        }
        Db.Execute($"""
            CREATE TABLE "ExistingParityReference" ("Id" integer NOT NULL PRIMARY KEY,
                "GuidTarget" {guidType} NULL, "TextTarget" {textType} NULL, "IntTarget" {intType} NULL)
            """);
        foreach (var column in new[] { "GuidTarget", "TextTarget", "IntTarget" })
            Db.Execute($"CREATE INDEX {Quote("ix_ExistingParityReference_" + column)} ON {Quote("ExistingParityReference")} ({Quote(column)})");
        Db.Execute($"""
            INSERT INTO "ExistingParityReference" ("Id", "GuidTarget", "TextTarget", "IntTarget")
            VALUES (1, {guidSql}, {TextLiteral(text)}, {NumberLiteral(number)})
            """);
        var model = new SpoModelBuilder().AddModule<ExistingParityKeyModule>().UseSchemaMode(SpoSchemaMode.CheckOnly).Build(NewProvider());
        using (var space = Open(model))
        {
            var holder = Assert.IsType<ExistingParityReference>(space.GetObjectByKey<ExistingParityReference>(1));
            Assert.Equal(guid, Assert.IsType<ExistingGuidKey>(holder.GuidTarget).Id);
            Assert.Equal(text, Assert.IsType<ExistingParityTextKey>(holder.TextTarget).Id);
            Assert.Equal(number, Assert.IsType<ExistingIntKey>(holder.IntTarget).Id);
        }
        using (var space = Open(model))
        {
            var g = Assert.IsType<ExistingGuidKey>(space.GetObjectByKey<ExistingGuidKey>(guid));
            var t = Assert.IsType<ExistingParityTextKey>(space.GetObjectByKey<ExistingParityTextKey>(text));
            var n = Assert.IsType<ExistingIntKey>(space.GetObjectByKey<ExistingIntKey>(number));
            Assert.Equal((1, 1, 1), (g.Count, t.Count, n.Count));
            Db.Execute("""UPDATE "ExistingGuidKey" SET "Count" = 2""");
            Db.Execute("""UPDATE "ExistingParityTextKey" SET "Count" = 3""");
            Db.Execute("""UPDATE "ExistingIntKey" SET "Count" = 4""");
            space.Refresh();
            Assert.Equal((2, 3, 4), (g.Count, t.Count, n.Count));
            space.Delete(Assert.IsType<ExistingParityReference>(space.GetObjectByKey<ExistingParityReference>(1)));
            space.Delete(g);
            space.Delete(t);
            space.Delete(n);
            space.CommitChanges();
        }
        using var read = Open(model);
        Assert.Null(read.GetObjectByKey<ExistingGuidKey>(guid));
        Assert.Null(read.GetObjectByKey<ExistingParityTextKey>(text));
        Assert.Null(read.GetObjectByKey<ExistingIntKey>(number));
    }

    private void CheckValues(SpoModel model, List<Column> columns, string names, bool copy, HashSet<(string Name, string Type)> queried)
    {
        using (var space = Open(model))
        {
            var query = space.Query<ExistingParityRow>();
            var entities = query.OrderBy(x => x.Id).ToList();
            Assert.Equal(Enumerable.Range(1, RowCount), entities.Select(x => x.Id));
            foreach (var column in columns)
            {
                column.Read(entities, written: false);
                if (queried.Add((column.Name, column.Type)))
                    column.Query(query);
            }
            foreach (var column in columns)
                column.Write(entities);
            space.CommitChanges();
        }

        var stored = Db.Rows($"""SELECT {names} FROM "{Table}" ORDER BY "Id" """);
        Assert.Equal(RowCount, stored.Count);
        for (var i = 0; i < columns.Count; i++)
            columns[i].ReadRaw(stored.Select(row => row[i]).ToList());
        using var reopened = Open(model);
        var rows = reopened.Query<ExistingParityRow>();
        var entitiesAfter = rows.OrderBy(x => x.Id).ToList();
        foreach (var column in columns)
            column.Read(entitiesAfter, written: true);

        if (copy)
        {
            Assert.Equal(RowCount, rows.ExecuteUpdate(s => s.Set(x => x.Copy, x => x.Number)));
            Assert.Equal(entitiesAfter.Select(x => x.Number), rows.OrderBy(x => x.Id).Select(x => x.Copy).ToList());
        }
        foreach (var column in columns)
            column.OutsideRange(rows, () => reopened.CommitChanges());
    }

    private abstract class Column(string name, string type, bool optional)
    {
        public string Name => name;
        public string Type => type;
        public bool Optional => optional;
        public abstract string Seed(int i);
        public abstract void Read(List<ExistingParityRow> rows, bool written);
        public abstract void ReadRaw(List<object?> values);
        public abstract void Write(List<ExistingParityRow> rows);
        public abstract void Query(IQueryable<ExistingParityRow> rows);
        public abstract void OutsideRange(IQueryable<ExistingParityRow> rows, Action commit);
    }

    private sealed record Operations<T>(
        bool Relational = false, bool Extrema = false, bool Comparable = true,
        bool LongList = true, bool FixedText = false, Func<int, T>? More = null,
        Func<IQueryable<ExistingParityRow>, Expression<Func<ExistingParityRow, T>>, decimal>? Sum = null);

    private sealed class Column<T> : Column
    {
        private readonly Expression<Func<ExistingParityRow, T>> select;
        private readonly Func<ExistingParityRow, T> get;
        private readonly Action<ExistingParityRow, T> set;
        private readonly T[] values;
        private readonly Func<T, string> literal;
        private readonly Func<T, object?, bool> raw;
        private readonly Operations<T> ops;
        private readonly T[] outside;

        public Column(string type, bool optional, Expression<Func<ExistingParityRow, T>> select,
            T[] values, Func<T, string> literal, Func<T, object?, bool> raw, Operations<T> ops, T[] outside)
            : base(((MemberExpression)select.Body).Member.Name, type, optional)
        {
            this.select = select;
            get = select.Compile();
            var value = Expression.Parameter(typeof(T));
            set = Expression.Lambda<Action<ExistingParityRow, T>>(Expression.Assign(select.Body, value), select.Parameters[0], value).Compile();
            this.values = values;
            this.literal = literal;
            this.raw = raw;
            this.ops = ops;
            this.outside = outside;
        }

        private T Value(int i, bool written)
        {
            var index = written ? (i + 1) % RowCount : i;
            if (Optional && index == RowCount - 1)
                return default!; // Only selectors that accept null are marked optional.
            return values[index == values.Length && index == RowCount - 1 ? 2 : index % values.Length];
        }

        public override string Seed(int i) => Value(i, false) is { } value ? literal(value) : "NULL";

        public override void Read(List<ExistingParityRow> rows, bool written)
        {
            for (var i = 0; i < rows.Count; i++)
                EqualValue(Value(i, written), get(rows[i]), $"entity {rows[i].Id}");
        }

        public override void ReadRaw(List<object?> stored)
        {
            for (var i = 0; i < stored.Count; i++)
            {
                var expected = Value(i, true);
                Assert.True(expected is null ? stored[i] is null : raw(expected, stored[i]),
                    $"{Name} ({Type}), row {i + 1}: stored {stored[i] ?? "NULL"}, logical value {expected}");
            }
        }

        public override void Write(List<ExistingParityRow> rows)
        {
            for (var i = 0; i < rows.Count; i++)
                set(rows[i], Value(i, true));
        }

        public override void Query(IQueryable<ExistingParityRow> rows)
        {
            var expected = Enumerable.Range(0, RowCount).Select(i => (Id: i + 1, Value: Value(i, false))).ToList();
            var projected = rows.OrderBy(x => x.Id).Select(select).ToList();
            Assert.Equal(expected.Count, projected.Count);
            for (var i = 0; i < projected.Count; i++)
                EqualValue(expected[i].Value, projected[i], $"projection {i + 1}");
            if (!ops.Comparable)
            {
                Refused(() => rows.Where(Compare(ExpressionType.Equal, values[1])).Count());
                if (ops.Sum is { } refusedSum)
                    Refused(() => refusedSum(rows, select));
                return;
            }

            var pivot = values[1];
            Predicate(ExpressionType.Equal, pivot);
            Predicate(ExpressionType.NotEqual, pivot);
            if (ops.Relational)
            {
                Predicate(ExpressionType.LessThan, pivot);
                Predicate(ExpressionType.GreaterThan, pivot);
            }
            if (Optional)
            {
                Predicate(ExpressionType.Equal, Value(RowCount - 1, false));
                Predicate(ExpressionType.NotEqual, Value(RowCount - 1, false));
            }
            T[] shortList = [values[0], values[1]];
            InList(shortList, refused: false);
            if (ops.More is { } more)
                InList(Enumerable.Range(1, 3001).Select(more).Concat(shortList).ToArray(), !ops.LongList);
            if (ops.FixedText)
            {
                foreach (var text in new[] { "a ", "123456789 " })
                    Assert.Equal("SPO1105", Assert.Throws<SpoValueException>(() => rows.Where(Compare(ExpressionType.Equal, (T)(object)text)).Count()).Code);
            }

            {
                var found = rows.GroupBy(select).Select(g => new { g.Key, Count = g.Count() }).ToList();
                var groups = expected.GroupBy(x => x.Value).Select(g => (g.Key, Count: g.Count())).ToList();
                Assert.Equal(groups.Count, found.Count);
                foreach (var (key, count) in groups)
                    Assert.Equal(count, Assert.Single(found, g => EqualityComparer<T>.Default.Equals(key, g.Key)).Count);
                Assert.Equal(groups.Count, rows.Select(select).Distinct().ToList().Count);
            }

            var order = Comparer<T>.Create((a, b) => a is string sa && b is string sb
                ? StringComparer.Ordinal.Compare(sa, sb) : Comparer<T>.Default.Compare(a, b));
            var sorted = expected.OrderBy(x => x.Value, order).ThenBy(x => x.Id).Select(x => x.Id).ToList();
            var ordered = rows.OrderBy(select).ThenBy(x => x.Id);
            Assert.Equal(sorted, ordered.Select(x => x.Id).ToList());
            Assert.Equal(sorted.Skip(2).Take(3), ordered.Skip(2).Take(3).Select(x => x.Id).ToList());

            if (ops.Extrema)
            {
                EqualValue(expected.Min(x => x.Value), rows.Min(select), "Min");
                EqualValue(expected.Max(x => x.Value), rows.Max(select), "Max");
            }
            if (ops.Sum is { } sum)
            {
                // Keep overflow and provider accumulator widths out of this comparison.
                var logical = expected.Where(x => x.Id is >= 5 and <= 7).Sum(x => Convert.ToDecimal(x.Value, Invariant));
                Assert.Equal(logical, sum(rows.Where(x => x.Id >= 5 && x.Id <= 7), select));
            }

            void Predicate(ExpressionType op, T operand)
            {
                var predicate = Compare(op, operand);
                var expectedIds = expected.Where(x => op switch
                {
                    ExpressionType.Equal => EqualityComparer<T>.Default.Equals(x.Value, operand),
                    ExpressionType.NotEqual => !EqualityComparer<T>.Default.Equals(x.Value, operand),
                    ExpressionType.LessThan => x.Value is not null && Comparer<T>.Default.Compare(x.Value, operand) < 0,
                    _ => x.Value is not null && Comparer<T>.Default.Compare(x.Value, operand) > 0,
                }).Select(x => x.Id).ToList();
                var filtered = rows.Where(predicate);
                Assert.Equal(expectedIds, filtered.OrderBy(x => x.Id).Select(x => x.Id).ToList());
                Assert.Equal(expectedIds.Count, filtered.Count());
            }

            void InList(T[] list, bool refused)
            {
                Expression<Func<T, bool>> capture = v => Enumerable.Contains(list, v);
                var call = (MethodCallExpression)capture.Body;
                var contains = Expression.Lambda<Func<ExistingParityRow, bool>>(
                    call.Update(null, [call.Arguments[0], select.Body]), select.Parameters);
                var filtered = rows.Where(contains);
                if (refused)
                    Refused(() => filtered.ToList());
                else
                    Assert.Equal(expected.Where(x => list.Contains(x.Value)).Select(x => x.Id), filtered.OrderBy(x => x.Id).Select(x => x.Id).ToList());
            }
        }

        public override void OutsideRange(IQueryable<ExistingParityRow> rows, Action commit)
        {
            foreach (var value in outside)
            {
                Assert.Empty(rows.Where(Compare(ExpressionType.Equal, value)).ToList());
                var code = value is string ? "SPO1077" : "SPO1506";
                var row = rows.Single(x => x.Id == 1);
                var before = get(row);
                set(row, value);
                Assert.Equal(code, Assert.Throws<SpoValueException>(commit).Code);
                Assert.Equal(before, rows.Where(x => x.Id == 1).Select(select).Single());
                set(row, before);
            }
        }

        private Expression<Func<ExistingParityRow, bool>> Compare(ExpressionType op, T value)
        {
            Expression<Func<T>> capture = () => value;
            return Expression.Lambda<Func<ExistingParityRow, bool>>(Expression.MakeBinary(op, select.Body, capture.Body), select.Parameters);
        }

        private void EqualValue(T? expected, T? actual, string call)
        {
            Assert.True(EqualityComparer<T>.Default.Equals(expected, actual), $"{Name} ({Type}) {call}: expected {expected}, actual {actual}");
            if (actual is DateTime stamp)
                Assert.Equal(DateTimeKind.Utc, stamp.Kind);
            if (actual is decimal amount)
                Assert.Equal(2, amount.Scale);
        }
    }

    private static void Refused(Action call) => Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(call).Code);

    private static string Quote(string identifier) => $"\"{identifier}\"";
    private static string TextLiteral(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    private static string NumberLiteral<T>(T value) where T : IFormattable => value.ToString(null, Invariant);
    private static bool RawNumber<T>(T expected, object? actual) => actual is not null && Convert.ToDecimal(expected, Invariant) == Convert.ToDecimal(actual, Invariant);

    private List<Column> Columns(Shape shape)
    {
        var result = new List<Column>();
        void Pair<T>(string type, Expression<Func<ExistingParityRow, T>> required, Expression<Func<ExistingParityRow, T?>> optional,
            T[] values, Func<T, string> literal, Func<T, object?, bool> raw, Operations<T> operations, Operations<T?> optionalOperations, T[]? outside = null) where T : struct
        {
            result.Add(new Column<T>(type, false, required, values, literal, raw, operations, outside ?? []));
            result.Add(new Column<T?>(type, true, optional, values.Select(v => (T?)v).ToArray(),
                v => v is { } value ? literal(value) : "NULL", (v, a) => v is { } value && raw(value, a), optionalOperations,
                (outside ?? []).Select(v => (T?)v).ToArray()));
        }

        var (min, max) = shape.Number == "smallint" ? ((int)short.MinValue, (int)short.MaxValue) : (int.MinValue, int.MaxValue);
        Pair(shape.Number, x => x.Number, x => x.MaybeNumber, [min, min + 1, max - 1, max, -7, 0, 5],
            NumberLiteral, RawNumber, new(true, true, More: i => i, Sum: (q, s) => q.Sum(s)),
            new(true, true, More: i => i, Sum: (q, s) => q.Sum(s) ?? 0), shape.Number == "smallint" ? [max + 1, min - 1] : []);
        var (low, high) = shape.Wide switch
        {
            "smallint" => ((long)short.MinValue, (long)short.MaxValue),
            "int" or "integer" => ((long)int.MinValue, (long)int.MaxValue),
            _ => (long.MinValue, long.MaxValue),
        };
        Pair(shape.Wide, x => x.Wide, x => x.MaybeWide, [low, low + 1, high - 1, high, -9, 0, 3], NumberLiteral, RawNumber,
            new(true, true, More: i => i, Sum: (q, s) => q.Sum(s)), new(true, true, More: i => i, Sum: (q, s) => q.Sum(s) ?? 0),
            high == long.MaxValue ? [] : [high + 1, low - 1]);

        var integerFlag = shape.Flag is not ("boolean" or "bit");
        string FlagLiteral(bool flag) => shape.Flag == "bit" ? $"CAST('{flag}' AS bit)"
            : integerFlag ? (flag ? "1" : "0") : (flag ? "TRUE" : "FALSE");
        Pair(shape.Flag, x => x.Flag, x => x.MaybeFlag, [false, true], FlagLiteral,
            (v, a) => integerFlag ? a is not null && RawNumber(v ? 1 : 0, a) : a is bool b && b == v,
            new(More: i => i % 2 == 0), new(More: i => i % 2 == 0));

        var fixedText = shape.Label.StartsWith("char(", StringComparison.Ordinal) || shape.Label.StartsWith("nchar(", StringComparison.Ordinal);
        var bounded = shape.Label.Contains("(8)", StringComparison.Ordinal);
        var labelOps = new Operations<string>(FixedText: fixedText, More: i => "q" + NumberLiteral(i));
        var maybeLabelOps = new Operations<string?>(FixedText: fixedText, More: i => "q" + NumberLiteral(i));
        bool RawLabel(string? v, object? a) => a is string s && s == (fixedText ? v?.PadRight(8) : v);
        string[] labels = ["", "a", "b'eta", "12345678", " x", "zz", "1234567"];
        result.Add(new Column<string>(shape.Label, false, x => x.Label, labels, TextLiteral, RawLabel, labelOps, bounded ? ["123456789"] : []));
        result.Add(new Column<string?>(shape.Label, true, x => x.MaybeLabel, labels, v => TextLiteral(v ?? ""), RawLabel, maybeLabelOps, bounded ? ["123456789"] : []));

        var utcText = shape.Stamp == "TEXT";
        var offset = shape.Stamp.StartsWith("datetimeoffset", StringComparison.Ordinal);
        var legacy = shape.Stamp == "datetime";
        var longDates = !offset && !legacy && shape.Stamp != "datetime2(7)";
        var fraction = legacy ? Epoch.AddMilliseconds(10) : Epoch.AddTicks(1234560);
        var dateValues = new[] { Epoch, fraction, Epoch.AddDays(-1), Epoch.AddDays(1), Epoch.AddYears(10), Epoch.AddYears(-10), Epoch.AddSeconds(1) };
        string StampLiteral(DateTime stamp) => TextLiteral(utcText && stamp == Epoch ? "2000-01-01 00:00:00" : offset
            ? new DateTimeOffset(stamp).ToOffset(TimeSpan.FromHours(-4)).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffffzzz", Invariant)
            : stamp.ToString(utcText || shape.Stamp == "timestamp with time zone" ? "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'"
                : legacy ? "yyyy-MM-dd'T'HH:mm:ss.fff" : "yyyy-MM-dd'T'HH:mm:ss.fffffff", Invariant));
        bool RawStamp(DateTime v, object? a) => a switch
        {
            string s => s == v.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", Invariant),
            DateTime t => t.Ticks == v.Ticks,
            DateTimeOffset t => t.Offset == TimeSpan.Zero && t.UtcDateTime == v,
            _ => false,
        };
        Pair(shape.Stamp, x => x.Stamp, x => x.MaybeStamp, dateValues, StampLiteral, RawStamp,
            new(true, true, LongList: longDates, More: i => Epoch.AddSeconds(i)),
            new(true, true, LongList: longDates, More: i => Epoch.AddSeconds(i)));

        const decimal limit = 9_999_999_999.99m;
        var scaled = shape.Amount == "INTEGER";
        var decimalText = shape.Amount == "TEXT";
        string AmountLiteral(decimal v) => scaled ? NumberLiteral((long)(v * 100m)) : decimalText ? TextLiteral(NumberLiteral(v)) : NumberLiteral(v);
        bool RawAmount(decimal v, object? a) => scaled ? a is long n && n == v * 100m
            : decimalText ? a is string s && s == v.ToString("F2", Invariant) : a is decimal d && d == v;
        Pair(shape.Amount, x => x.Amount, x => x.MaybeAmount, [-limit, -limit + 0.01m, limit - 0.01m, limit, -0.01m, 0m, 0.01m], AmountLiteral, RawAmount,
            new(true, true, !decimalText, More: i => i / 100m, Sum: (q, s) => q.Sum(s)),
            new(true, true, !decimalText, More: i => i / 100m, Sum: (q, s) => q.Sum(s) ?? 0));

        var textGuid = shape.Token is "text" or "char(36)" or "nchar(36)" or "nvarchar(36)";
        static Guid Token(int i) => new(i, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        Pair(shape.Token, x => x.Token, x => x.MaybeToken, [Guid.Empty, Token(1), Token(2), Token(3)],
            v => textGuid ? TextLiteral(v.ToString("D")) : Db.GuidLiteral(v),
            (v, a) => textGuid ? a is string s && s == v.ToString("D") : a is not null && Db.ToGuid(a) == v,
            new(More: i => Token(100 + i)), new(More: i => Token(100 + i)));
        return result;
    }
}
