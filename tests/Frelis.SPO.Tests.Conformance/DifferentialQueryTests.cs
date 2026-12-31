using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum DifferentialStatus : long
{
    Early = long.MinValue,
    Middle = 0,
    Late = long.MaxValue,
}

[SpoEntity("d1327544-7077-4906-88b0-4459c33c168e")]
public partial class DifferentialEntity : SPOLiteObject<int>
{
    [SpoField(1)] public bool? Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(2)] public int? Quantity { get => field; set => SetPropertyValue(nameof(Quantity), ref field, value); }
    [SpoField(3)] public long? WideQuantity { get => field; set => SetPropertyValue(nameof(WideQuantity), ref field, value); }
    [SpoField(4), SpoPrecision(18, 4)] public decimal? Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(5)] public double? Measure { get => field; set => SetPropertyValue(nameof(Measure), ref field, value); }
    [SpoField(6), SpoMaxLength(40)] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
    [SpoField(7)] public Guid? Token { get => field; set => SetPropertyValue(nameof(Token), ref field, value); }
    [SpoField(8)] public DateTime? Timestamp { get => field; set => SetPropertyValue(nameof(Timestamp), ref field, value); }
    [SpoField(9)] public DateTimeOffset? Offset { get => field; set => SetPropertyValue(nameof(Offset), ref field, value); }
    [SpoField(10)] public byte[]? Bytes { get => field; set => SetPropertyValue(nameof(Bytes), ref field, value); }
    [SpoField(11)] public DateOnly? Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(12)] public TimeOnly? Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(13)] public DifferentialStatus? Status { get => field; set => SetPropertyValue(nameof(Status), ref field, value); }
    [SpoField(14)] public bool DirectFlag { get => field; set => SetPropertyValue(nameof(DirectFlag), ref field, value); }
    [SpoField(15)] public int? OtherQuantity { get => field; set => SetPropertyValue(nameof(OtherQuantity), ref field, value); }
    [SpoField(16), SpoPrecision(12, 4)] public decimal? Subtotal { get => field; set => SetPropertyValue(nameof(Subtotal), ref field, value); }
}

public sealed class DifferentialQueryModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [DifferentialEntity.SpoMetadata];
}

public sealed record DifferentialRowValue<T>(int Key, T Value);

/// <summary>Compares a fixed-seed matrix of translated queries with their CLR filters, ordering and projections.</summary>
public abstract class DifferentialQueryTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const int Seed = 557013;
    private static readonly DateTime Date = new(2026, 9, 7, 11, 23, 45, DateTimeKind.Utc);
    private static readonly string?[] Texts = [null, "", "a", "a ", "Z", "č", "Č", "ı", "ش", "中", "%", "_", "[", "'"];

    [ConformanceFact]
    public void SeededFiltersOrdersAndProjectionsAgreeWithLinqToObjects()
    {
        var provider = NewProvider();
        using var model = new SpoModelBuilder().AddModule<DifferentialQueryModule>()
            .UseStorageFormats(new SpoStorageFormats
            {
                Decimal = SpoDecimalFormat.ScaledInteger,
                DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
            })
            .Build(provider);
        var memory = SeedRows(model);
        using var space = Open(model);
        var query = space.Query<DifferentialEntity>();
        var random = new Random(Seed);
        // Keep the normal provider suite short. The extended leg uses the same deterministic stream.
        var iterations = Environment.GetEnvironmentVariable("SPO_EXTENDED_QUERY_CASES") == "1" ? 300 : 16;

        // SQL Server's binary ordering treats trailing spaces as equal. Text equality and returned values are still checked ordinally.
        IComparer<string?> textOrder = provider.Name == "SQL Server"
            ? Comparer<string?>.Create(static (left, right) => StringComparer.Ordinal.Compare(left?.TrimEnd(' '), right?.TrimEnd(' ')))
            : StringComparer.Ordinal;

        Compare(query, memory, random, iterations, row => row.Flag, sortColumn: false);
        Compare(query, memory, random, iterations, row => row.Quantity, range: true);
        Compare(query, memory, random, iterations, row => row.WideQuantity, range: true);
        Compare(query, memory, random, iterations, row => row.Amount, range: true);
        Compare(query, memory, random, iterations, row => row.Measure, range: true);
        Compare(query, memory, random, iterations, row => row.Text, order: textOrder);
        // Native GUID ordering differs between providers. Equality and projection still cover all seeded GUIDs.
        Compare(query, memory, random, iterations, row => row.Token, sortColumn: false);
        Compare(query, memory, random, iterations, row => row.Timestamp, range: true);
        Compare(query, memory, random, iterations, row => row.Offset, range: true);
        Compare(query, memory, random, iterations, row => row.Bytes, sortColumn: false, equality: BytesEqual);
        Compare(query, memory, random, iterations, row => row.Day, range: true);
        Compare(query, memory, random, iterations, row => row.Time, range: true);
        Compare(query, memory, random, iterations, row => row.Status);

        var refusal = Assert.Throws<SpoQueryNotSupportedException>(() => query.OrderBy(row => row.Bytes).ToList());
        Assert.Equal(SpoQueryNotSupportedException.ErrorCode, refusal.Code);
    }

    [ConformanceFact]
    public void CombinationsAgreeInLinqSavedFiltersAndBothInMemoryEvaluators()
    {
        const int seed = 557014;
        var random = new Random(seed);
        using var model = new SpoModelBuilder().AddModule<DifferentialQueryModule>()
            .UseStorageFormats(new SpoStorageFormats
            {
                Decimal = SpoDecimalFormat.ScaledInteger,
                DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
            })
            .Build(NewProvider());
        var memory = SeedRows(model);
        using var space = Open(model);
        var query = space.Query<DifferentialEntity>();
        var info = model.FindEntity(typeof(DifferentialEntity))!;
        var leaves = Leaves();
        var filters = new List<Expression<Func<DifferentialEntity, bool>>>(leaves);
        var trials = Environment.GetEnvironmentVariable("SPO_EXTENDED_QUERY_CASES") == "1" ? 600 : 64;
        for (var trial = 0; trial < trials; trial++)
            filters.Add(Combine(random, leaves, 3));

        for (var trial = 0; trial < filters.Count; trial++)
        {
            var expression = filters[trial];
            var context = $"Seed {seed}, trial {trial}, expression {expression}";
            try
            {
                var parsed = SpoFilter.FromLambda(expression);
                var json = parsed.ToJson();
                context += $", filter {json}";
                var restored = SpoFilter.FromJson<DifferentialEntity>(json);
                var evaluate = FilterEvaluator.Create(restored, info);
                var compiled = expression.Compile();
                var expected = memory.Where(compiled).Select(row => row.Id).ToArray();
                var expressionQuery = query.Where(expression);
                var filterQuery = query.Where(restored);

                EqualIds(expected, expressionQuery.OrderBy(row => row.Id).Select(row => row.Id), context + " (LINQ SQL)");
                EqualIds(expected, filterQuery.OrderBy(row => row.Id).Select(row => row.Id), context + " (saved filter SQL)");
                EqualIds(expected, memory.Where(row => evaluate.Matches(row, null)).Select(row => row.Id), context + " (saved filter in memory)");

                if (trial % 8 == 0)
                {
                    var skip = random.Next(0, 5);
                    var take = random.Next(1, 7);
                    EqualIds(expected.Skip(skip).Take(take), filterQuery.OrderBy(row => row.Id).Skip(skip).Take(take).Select(row => row.Id),
                        context + $" (skip {skip}, take {take})");
                    CheckNumericTerminals(expressionQuery, memory.Where(compiled), context);
                }
            }
            catch (Exception failure) when (failure is not Xunit.Sdk.XunitException)
            {
                throw new InvalidOperationException(context, failure);
            }
        }

        CheckNumericTerminals(query.Where(row => row.Id < 0), [], $"Seed {seed}, no matching rows");
        CheckNumericTerminals(query.Where(row => row.Id == 1), memory.Take(1), $"Seed {seed}, only null values");
    }

    [ConformanceFact]
    public void TwoHundredTextFilterOrdersAgreeWithLinqToObjects()
    {
        var provider = NewProvider();
        using var model = new SpoModelBuilder().AddModule<DifferentialQueryModule>().Build(provider);
        string?[] textValues = ["a ", "", null, "a", "A", "á", "Á", "a\u0301", "\uE000", "\U0001F600", "A ", "áa", " a"];
        var memory = new List<DifferentialEntity>();
        using (var seed = Open(model))
        {
            foreach (var text in textValues.Concat(textValues.Reverse()))
            {
                var row = seed.CreateObject<DifferentialEntity>(memory.Count + 1);
                row.Text = text;
                row.Quantity = memory.Count % 3 == 0 ? null : memory.Count % 3;
                memory.Add(row);
            }
            seed.CommitChanges();
        }

        // Default PostgreSQL/SQLite binary order compares UTF-8 bytes. SQL Server compares UTF-16
        // code units and gives space-padded strings the same sort key. Filtering remains ordinal.
        IComparer<string?> textOrder = provider.Name == "SQL Server"
            ? Comparer<string?>.Create(static (left, right) => StringComparer.Ordinal.Compare(left?.TrimEnd(' '), right?.TrimEnd(' ')))
            : Comparer<string?>.Create(CompareUtf8);
        var filters = new List<(string Name, Expression<Func<DifferentialEntity, bool>> Predicate)>();
        foreach (var value in textValues.Take(10))
        {
            var label = JsonSerializer.Serialize(value);
            filters.Add(($"text == {label}", row => row.Text == value));
            filters.Add(($"text != {label}", row => row.Text != value));
        }
        filters.AddRange([
            ("all seed rows", row => row.Id > 0),
            ("ordinal contains a", row => row.Text != null && row.Text.Contains("a", StringComparison.Ordinal)),
            ("ordinal starts with A", row => row.Text != null && row.Text.StartsWith("A", StringComparison.Ordinal)),
            ("ordinal ends with acute accent", row => row.Text != null && row.Text.EndsWith("\u0301", StringComparison.Ordinal)),
            ("NULL text or empty text", row => row.Text == null || row.Text == ""),
        ]);

        var orders = new (
            string Name,
            Func<IQueryable<DifferentialEntity>, IOrderedQueryable<DifferentialEntity>> Sql,
            Func<IEnumerable<DifferentialEntity>, IOrderedEnumerable<DifferentialEntity>> Memory)[]
        {
            ("text asc, id asc", q => q.OrderBy(r => r.Text).ThenBy(r => r.Id),
                rs => rs.OrderBy(r => r.Text, textOrder).ThenBy(r => r.Id)),
            ("text asc, id desc", q => q.OrderBy(r => r.Text).ThenByDescending(r => r.Id),
                rs => rs.OrderBy(r => r.Text, textOrder).ThenByDescending(r => r.Id)),
            ("text desc, id asc", q => q.OrderByDescending(r => r.Text).ThenBy(r => r.Id),
                rs => rs.OrderByDescending(r => r.Text, textOrder).ThenBy(r => r.Id)),
            ("text desc, id desc", q => q.OrderByDescending(r => r.Text).ThenByDescending(r => r.Id),
                rs => rs.OrderByDescending(r => r.Text, textOrder).ThenByDescending(r => r.Id)),
            ("quantity asc, text asc", q => q.OrderBy(r => r.Quantity).ThenBy(r => r.Text).ThenBy(r => r.Id),
                rs => rs.OrderBy(r => r.Quantity).ThenBy(r => r.Text, textOrder).ThenBy(r => r.Id)),
            ("quantity asc, text desc", q => q.OrderBy(r => r.Quantity).ThenByDescending(r => r.Text).ThenBy(r => r.Id),
                rs => rs.OrderBy(r => r.Quantity).ThenByDescending(r => r.Text, textOrder).ThenBy(r => r.Id)),
            ("quantity desc, text asc", q => q.OrderByDescending(r => r.Quantity).ThenBy(r => r.Text).ThenBy(r => r.Id),
                rs => rs.OrderByDescending(r => r.Quantity).ThenBy(r => r.Text, textOrder).ThenBy(r => r.Id)),
            ("quantity desc, text desc", q => q.OrderByDescending(r => r.Quantity).ThenByDescending(r => r.Text).ThenBy(r => r.Id),
                rs => rs.OrderByDescending(r => r.Quantity).ThenByDescending(r => r.Text, textOrder).ThenBy(r => r.Id)),
        };

        Assert.Equal(200, filters.Count * orders.Length);
        using var space = Open(model);
        var query = space.Query<DifferentialEntity>();
        var info = model.FindEntity(typeof(DifferentialEntity))!;
        var mismatches = new List<string>();
        foreach (var (filterName, predicate) in filters)
        {
            var saved = SpoFilter.FromJson<DifferentialEntity>(SpoFilter.FromLambda(predicate).ToJson());
            var evaluator = FilterEvaluator.Create(saved, info);
            var expectedRows = memory.Where(predicate.Compile()).ToArray();
            var evaluatedRows = memory.Where(row => evaluator.Matches(row, null)).ToArray();
            foreach (var (orderName, sqlOrder, memoryOrder) in orders)
            {
                var expected = memoryOrder(expectedRows).Select(row => row.Id).ToArray();
                var context = $"{provider.Name}, {filterName}, {orderName}";
                CheckTextOrder(expected, sqlOrder(query.Where(predicate)).Select(row => row.Id), context + " (LINQ SQL)", mismatches);
                CheckTextOrder(expected, sqlOrder(query.Where(saved)).Select(row => row.Id), context + " (saved filter SQL)", mismatches);
                CheckTextOrder(expected, memoryOrder(evaluatedRows).Select(row => row.Id), context + " (saved filter in memory)", mismatches);
            }
        }

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }

    private static int CompareUtf8(string? left, string? right)
    {
        if (left is null || right is null)
            return StringComparer.Ordinal.Compare(left, right);

        return Encoding.UTF8.GetBytes(left).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(right));
    }

    private static void CheckTextOrder(int[] expected, IEnumerable<int> result, string context, List<string> mismatches)
    {
        var actual = result.ToArray();
        if (!expected.SequenceEqual(actual))
            mismatches.Add($"{context}: expected [{string.Join(", ", expected)}], actual [{string.Join(", ", actual)}].");
    }

    private static IReadOnlyList<Expression<Func<DifferentialEntity, bool>>> Leaves()
    {
        int? target = 0;
        int?[] singleton = [0];
        int?[] many = [-1, 0, int.MaxValue];
        int?[] withNull = [null, 1, int.MinValue];
        int?[] empty = [];
        var leaves = new List<Expression<Func<DifferentialEntity, bool>>>
        {
            row => row.Quantity == target,
            row => row.Quantity != target,
            row => row.Quantity < target,
            row => row.Quantity <= target,
            row => row.Quantity > target,
            row => row.Quantity >= target,
            row => row.Quantity == null,
            row => row.Quantity != null,
            row => row.DirectFlag,
            row => !row.DirectFlag,
            row => row.Quantity == row.OtherQuantity,
            row => row.Quantity != row.OtherQuantity,
            row => row.Quantity < row.OtherQuantity,
            row => row.Quantity >= row.OtherQuantity,
            row => target < row.Quantity,
            row => target >= row.Quantity,
            row => empty.Contains(row.Quantity),
            row => !empty.Contains(row.Quantity),
            row => singleton.Contains(row.Quantity),
            row => !singleton.Contains(row.Quantity),
            row => many.Contains(row.Quantity),
            row => !many.Contains(row.Quantity),
            row => withNull.Contains(row.Quantity),
            row => !withNull.Contains(row.Quantity),
        };

        foreach (var text in new[] { "", "%", "_", "[", "'", "a " })
        {
            leaves.Add(row => row.Text != null && row.Text.Contains(text, StringComparison.Ordinal));
            leaves.Add(row => !(row.Text != null && row.Text.Contains(text, StringComparison.Ordinal)));
            leaves.Add(row => row.Text != null && row.Text.StartsWith(text, StringComparison.Ordinal));
            leaves.Add(row => !(row.Text != null && row.Text.StartsWith(text, StringComparison.Ordinal)));
            leaves.Add(row => row.Text != null && row.Text.EndsWith(text, StringComparison.Ordinal));
            leaves.Add(row => !(row.Text != null && row.Text.EndsWith(text, StringComparison.Ordinal)));
        }
        return leaves;
    }

    private static Expression<Func<DifferentialEntity, bool>> Combine(
        Random random, IReadOnlyList<Expression<Func<DifferentialEntity, bool>>> leaves, int depth)
    {
        var row = Expression.Parameter(typeof(DifferentialEntity), "row");

        Expression Branch(int remaining)
        {
            switch (remaining == 0 ? 0 : random.Next(4))
            {
                case 0:
                    var leaf = leaves[random.Next(leaves.Count)];
                    return new ParameterSubstitution(leaf.Parameters[0], row).Visit(leaf.Body)!;
                case 1:
                    return Expression.AndAlso(Branch(remaining - 1), Branch(remaining - 1));
                case 2:
                    return Expression.OrElse(Branch(remaining - 1), Branch(remaining - 1));
                default:
                    return Expression.Not(Branch(remaining - 1));
            }
        }

        return Expression.Lambda<Func<DifferentialEntity, bool>>(Branch(depth), row);
    }

    private sealed class ParameterSubstitution(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }

    private static void EqualIds(IEnumerable<int> expected, IEnumerable<int> actual, string context)
    {
        var wanted = expected.ToArray();
        var found = actual.ToArray();
        Assert.True(wanted.SequenceEqual(found), $"{context}: expected [{string.Join(", ", wanted)}], actual [{string.Join(", ", found)}].");
    }

    private static void CheckNumericTerminals(IQueryable<DifferentialEntity> query, IEnumerable<DifferentialEntity> memory, string context)
    {
        var rows = memory.ToArray();
        Assert.True(rows.Length == query.Count(), context + " (Count)");
        Assert.True((rows.Length != 0) == query.Any(), context + " (Any)");

        Assert.True(rows.Min(row => row.OtherQuantity) == query.Min(row => row.OtherQuantity), context + " (Min Int32)");
        Assert.True(rows.Max(row => row.OtherQuantity) == query.Max(row => row.OtherQuantity), context + " (Max Int32)");
        Assert.True(rows.Sum(row => row.OtherQuantity) == query.Sum(row => row.OtherQuantity), context + " (Sum Int32)");
        Assert.True(rows.Min(row => row.Subtotal) == query.Min(row => row.Subtotal), context + " (Min Decimal)");
        Assert.True(rows.Max(row => row.Subtotal) == query.Max(row => row.Subtotal), context + " (Max Decimal)");
        Assert.True(rows.Sum(row => row.Subtotal) == query.Sum(row => row.Subtotal), context + " (Sum Decimal)");

        // Keep integral sums within Int64 and use exactly representable operands for floating-point sums.
        var longs = query.Where(row => row.WideQuantity == null || (row.WideQuantity > long.MinValue && row.WideQuantity < long.MaxValue));
        var memoryLongs = rows.Where(row => row.WideQuantity == null || (row.WideQuantity > long.MinValue && row.WideQuantity < long.MaxValue)).ToArray();
        Assert.True(memoryLongs.Min(row => row.WideQuantity) == longs.Min(row => row.WideQuantity), context + " (Min Int64)");
        Assert.True(memoryLongs.Max(row => row.WideQuantity) == longs.Max(row => row.WideQuantity), context + " (Max Int64)");
        Assert.True(memoryLongs.Sum(row => row.WideQuantity) == longs.Sum(row => row.WideQuantity), context + " (Sum Int64)");
        var doubles = query.Where(row => row.Measure == null || row.Measure == -1.25 || row.Measure == 0 || row.Measure == 1.25);
        var memoryDoubles = rows.Where(row => row.Measure == null || row.Measure == -1.25 || row.Measure == 0 || row.Measure == 1.25).ToArray();
        Assert.True(memoryDoubles.Min(row => row.Measure) == doubles.Min(row => row.Measure), context + " (Min Double)");
        Assert.True(memoryDoubles.Max(row => row.Measure) == doubles.Max(row => row.Measure), context + " (Max Double)");
        Assert.True(memoryDoubles.Sum(row => row.Measure) == doubles.Sum(row => row.Measure), context + " (Sum Double)");
    }

    private IReadOnlyList<DifferentialEntity> SeedRows(SpoModel model)
    {
        using var space = Open(model);
        var rows = new List<DifferentialEntity>();
        for (var index = 0; index < 36; index++)
        {
            var row = space.CreateObject<DifferentialEntity>(index + 1);
            row.Flag = Pick<bool?>(index, null, false, true);
            row.Quantity = Pick<int?>(index, null, int.MinValue, -1, 0, 1, int.MaxValue);
            row.WideQuantity = Pick<long?>(index * 3, null, long.MinValue, -9007199254740993L, 0, 9007199254740993L, long.MaxValue, 1);
            row.Amount = Pick<decimal?>(index, null, -99999999999999.9999m, -0.0001m, 0m, 0.0001m, 99999999999999.9999m);
            row.Measure = Pick<double?>(index * 2, null, -double.MaxValue, -1.25, 0, double.Epsilon, 1.25, double.MaxValue);
            row.Text = Texts[index % Texts.Length];
            row.Token = Pick<Guid?>(index, null, Guid.Empty, new Guid("1ab219af-a914-4598-8bfd-c7d758ecc633"), new Guid("ed44e4fe-537c-46c0-a201-a99f5e3883b8"));
            row.Timestamp = Pick<DateTime?>(index, null, Date.AddDays(-1), Date, Date.AddTicks(1_234_560), Date.AddDays(1));
            row.Offset = Pick<DateTimeOffset?>(index, null, new DateTimeOffset(Date.AddDays(-1)), new DateTimeOffset(Date), new DateTimeOffset(Date.AddTicks(1_234_560)));
            row.Bytes = Pick<byte[]?>(index, null, [], [0], [1, 2, 255], [255]);
            row.Day = Pick<DateOnly?>(index, null, DateOnly.MinValue, DateOnly.FromDateTime(Date), DateOnly.MaxValue);
            row.Time = Pick<TimeOnly?>(index, null, TimeOnly.MinValue, new TimeOnly(11, 23, 45).Add(TimeSpan.FromTicks(1_234_560)), new TimeOnly(23, 59, 59));
            row.Status = Pick<DifferentialStatus?>(index, null, DifferentialStatus.Early, DifferentialStatus.Middle, DifferentialStatus.Late);
            row.DirectFlag = index % 2 == 0;
            row.OtherQuantity = index % 4 == 0 ? null : index - 17;
            row.Subtotal = index % 3 == 0 ? null : (index - 18) * 1.25m;
            rows.Add(row);
        }
        space.CommitChanges();
        return rows;
    }

    private static T Pick<T>(int index, params T[] values) => values[index % values.Length];

    private static bool BytesEqual(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    private static void Compare<T>(
        IQueryable<DifferentialEntity> database, IReadOnlyList<DifferentialEntity> memory, Random random, int iterations,
        Expression<Func<DifferentialEntity, T>> column, bool range = false, bool sortColumn = true, IComparer<T>? order = null,
        Func<T, T, bool>? equality = null)
    {
        var get = column.Compile();
        var body = (MemberExpression)column.Body;
        var key = Expression.Property(column.Parameters[0], nameof(DifferentialEntity.Id));
        var constructor = typeof(DifferentialRowValue<T>).GetConstructor([typeof(int), typeof(T)])!;
        var projection = Expression.Lambda<Func<DifferentialEntity, DifferentialRowValue<T>>>(
            Expression.New(constructor, key, column.Body), column.Parameters);
        var same = equality ?? EqualityComparer<T>.Default.Equals;

        for (var trial = 0; trial < iterations; trial++)
        {
            var anchor = random.Next(memory.Count);
            var expectedValue = get(memory[anchor]);
            var pivot = random.Next(1, memory.Count + 1);
            var descending = random.Next(2) == 1;
            var kind = trial % 4;

            // Keep the literal typed as the column, including nullable columns.
            Expression<Func<T>> literal = () => expectedValue;
            Expression restriction = kind switch
            {
                0 => Expression.Equal(column.Body, literal.Body),
                1 => Expression.NotEqual(column.Body, literal.Body),
                2 when range => Expression.LessThan(column.Body, literal.Body),
                _ => Expression.Constant(true),
            };
            var predicate = Expression.Lambda<Func<DifferentialEntity, bool>>(
                Expression.AndAlso(restriction, Expression.GreaterThanOrEqual(key, Expression.Constant(pivot))), column.Parameters);
            var selected = database.Where(predicate);
            var filter = predicate.Compile();
            IEnumerable<DifferentialEntity> expected = memory.Where(equality is null || kind is 2 or 3
                ? filter
                : row => row.Id >= pivot && same(get(row), expectedValue) == (kind == 0));

            // Some documented types support comparison but have no portable order, such as binary data and GUIDs.
            var orderByValue = sortColumn && kind != 0;
            var sorted = orderByValue
                ? (descending ? selected.OrderByDescending(column) : selected.OrderBy(column)).ThenBy(row => row.Id)
                : descending ? selected.OrderByDescending(row => row.Id) : selected.OrderBy(row => row.Id);
            expected = orderByValue
                ? (descending ? expected.OrderByDescending(get, order) : expected.OrderBy(get, order)).ThenBy(row => row.Id)
                : descending ? expected.OrderByDescending(row => row.Id) : expected.OrderBy(row => row.Id);

            var actual = sorted.Select(projection).ToList();
            var predicted = expected.Select(row => new DifferentialRowValue<T>(row.Id, get(row))).ToList();
            Assert.True(actual.Count == predicted.Count && actual.Zip(predicted).All(pair => pair.First.Key == pair.Second.Key && same(pair.First.Value, pair.Second.Value)),
                $"{body.Member.Name}, trial {trial}, seed {Seed}, anchor {anchor}, minimum key {pivot}, descending {descending}: " +
                $"expected keys [{string.Join(", ", predicted.Select(row => row.Key))}], actual [{string.Join(", ", actual.Select(row => row.Key))}].");
        }
    }
}
