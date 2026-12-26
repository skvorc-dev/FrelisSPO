using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum ParityKind
{
    Minus = -1,
    Zero = 0,
    One = 1,
    Two = 2,
    Hundred = 100,
}

[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a30")]
public partial class ParityRow : SPOLiteObject<int>
{
    [SpoField(1)] public int I { get => field; set => SetPropertyValue(nameof(I), ref field, value); }
    [SpoField(2)] public int? NI { get => field; set => SetPropertyValue(nameof(NI), ref field, value); }
    [SpoField(3)] public int J { get => field; set => SetPropertyValue(nameof(J), ref field, value); }
    [SpoField(4)] public long L { get => field; set => SetPropertyValue(nameof(L), ref field, value); }
    [SpoField(5)] public long? NL { get => field; set => SetPropertyValue(nameof(NL), ref field, value); }
    [SpoField(6)] public double D { get => field; set => SetPropertyValue(nameof(D), ref field, value); }
    [SpoField(7)] public double? ND { get => field; set => SetPropertyValue(nameof(ND), ref field, value); }
    [SpoField(8), SpoPrecision(18, 2)] public decimal M { get => field; set => SetPropertyValue(nameof(M), ref field, value); }
    [SpoField(9), SpoPrecision(18, 2)] public decimal? NM { get => field; set => SetPropertyValue(nameof(NM), ref field, value); }
    [SpoField(10)] public string S { get => field; set => SetPropertyValue(nameof(S), ref field, value); } = "";
    [SpoField(11)] public string? N { get => field; set => SetPropertyValue(nameof(N), ref field, value); }
    [SpoField(12)] public bool B { get => field; set => SetPropertyValue(nameof(B), ref field, value); }
    [SpoField(13)] public bool? NB { get => field; set => SetPropertyValue(nameof(NB), ref field, value); }
    [SpoField(14)] public Guid G { get => field; set => SetPropertyValue(nameof(G), ref field, value); }
    [SpoField(15)] public Guid? NG { get => field; set => SetPropertyValue(nameof(NG), ref field, value); }
    [SpoField(16)] public ParityKind K { get => field; set => SetPropertyValue(nameof(K), ref field, value); }
    [SpoField(17)] public ParityKind? NK { get => field; set => SetPropertyValue(nameof(NK), ref field, value); }
    [SpoField(18)] public DateTime At { get => field; set => SetPropertyValue(nameof(At), ref field, value); }
    [SpoField(19)] public DateTime? NAt { get => field; set => SetPropertyValue(nameof(NAt), ref field, value); }
    [SpoField(20)] public DateTimeOffset Off { get => field; set => SetPropertyValue(nameof(Off), ref field, value); }
    [SpoField(21)] public DateTimeOffset? NOff { get => field; set => SetPropertyValue(nameof(NOff), ref field, value); }
    [SpoField(22)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(23)] public DateOnly? NDay { get => field; set => SetPropertyValue(nameof(NDay), ref field, value); }
    [SpoField(24)] public TimeOnly Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(25)] public TimeOnly? NTime { get => field; set => SetPropertyValue(nameof(NTime), ref field, value); }

    [SpoAlias] public int CoalI => NI ?? -7;
    [SpoAlias] public int AbsJ => J >= -1000 && J < 0 ? -J : J;
    [SpoAlias] public string Label => N ?? S;
    [SpoAlias] public string Joined => S + "|" + N;
    [SpoAlias] public string Sign => B ? "y" : "n";
    [SpoAlias] public bool IsPositive => NI > 0;
    [SpoAlias] public decimal CoalM => NM ?? 0m;
    [SpoAlias] public decimal AbsM => M < 0m ? -M : M;
    [SpoAlias] public int Product => J >= -1000 && J <= 1000 ? J * J : 0;
}

public sealed class ParityModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ParityRow.SpoMetadata];
}

// Without aliases over decimals, which a model with the default decimal format refuses.
[SpoEntity("3c8a4f20-6d1e-4b7a-8f52-9e1d2c3b4a31")]
public partial class ParityStored : SPOLiteObject<int>
{
    [SpoField(1), SpoPrecision(18, 2)] public decimal M { get => field; set => SetPropertyValue(nameof(M), ref field, value); }
    [SpoField(2), SpoPrecision(18, 2)] public decimal? NM { get => field; set => SetPropertyValue(nameof(NM), ref field, value); }
    [SpoField(3)] public DateTimeOffset Off { get => field; set => SetPropertyValue(nameof(Off), ref field, value); }
}

public sealed class ParityStoredModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [ParityStored.SpoMetadata];
}

/// <summary>
/// A query on the database selects, orders, projects, groups and aggregates what LINQ to Objects does over the same objects, or is
/// refused with a typed error, or differs as <c>site/querying.md</c> says (#557). The same conditions are checked as saved filters, on the
/// database and in memory. Every value and expression is fixed: no random input, clock or current culture.
/// </summary>
public abstract class QueryResultParityTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static DateTime Utc(int y, int m, int d, int h = 0, int min = 0, int s = 0, int micro = 0) =>
        new DateTime(y, m, d, h, min, s, DateTimeKind.Utc).AddTicks(micro * 10L);

    private static Guid Id(string start) => Guid.Parse(start + "-0000-7000-8000-000000000000");

    private static readonly SpoStorageFormats Exact = new() { Decimal = SpoDecimalFormat.ScaledInteger, DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc };

    private (SpoModel Model, List<ParityRow> Data) Seed(SpoStorageFormats? formats = null)
    {
        var model = new SpoModelBuilder().AddModule<ParityModule>()
            .UseStorageFormats(formats ?? Exact)
            .Build(NewProvider());
        var inf = NewProvider().Name == "SQL Server" ? double.MaxValue : double.PositiveInfinity;
        using (var space = Open(model))
        {
            void Add(int id, Action<ParityRow> set)
            {
                var row = space.CreateObject<ParityRow>(id);
                row.At = Utc(2026, 1, 1);
                row.Off = new DateTimeOffset(Utc(2026, 1, 1));
                row.Day = new DateOnly(2026, 1, 1);
                row.J = 1;
                set(row);
            }
            Add(1, r => { r.I = 7; r.J = 2; r.NI = 1; r.L = 7; r.NL = 7; r.D = 2.5; r.ND = 2.5; r.M = 2.50m; r.NM = 2.50m; r.S = "alpha"; r.N = "alpha"; r.B = true; r.NB = true; r.G = Id("00000001"); r.NG = r.G; r.K = ParityKind.One; r.NK = ParityKind.One; r.At = Utc(2025, 12, 31, 23, 59, 59, 999999); r.NAt = r.At; r.Off = new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.Zero); r.NOff = r.Off; r.Day = new DateOnly(2025, 12, 31); r.NDay = r.Day; r.Time = new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9_999_990)); r.NTime = r.Time; });
            Add(2, r => { r.I = -7; r.J = 2; r.NI = -1; r.L = -7; r.NL = -7; r.D = -2.5; r.ND = -2.5; r.M = -2.50m; r.NM = -2.50m; r.S = "Alpha"; r.N = "Alpha"; r.B = false; r.NB = false; r.G = Id("01000000"); r.K = ParityKind.Two; r.NK = ParityKind.Zero; r.At = Utc(2026, 1, 1); r.NAt = r.At; r.Off = new DateTimeOffset(Utc(2026, 6, 30, 12, 0, 0, 5)); r.NOff = r.Off; r.Time = new TimeOnly(0, 0, 0); r.NTime = r.Time; });
            Add(3, r => { r.I = 0; r.J = -3; r.NI = 0; r.L = 0; r.NL = 0; r.D = 0.0; r.ND = -0.0; r.M = 0m; r.NM = 0m; r.S = ""; r.N = ""; r.B = true; r.NB = null; r.G = Guid.Empty; r.NG = Guid.Empty; r.K = ParityKind.Zero; r.At = Utc(1969, 12, 31, 23, 59, 59, 500000); r.NAt = r.At; r.Day = new DateOnly(1, 1, 1); r.NDay = r.Day; r.Time = new TimeOnly(12, 0, 0, 500); r.NTime = r.Time; });
            Add(4, r => { r.I = 5; r.J = 3; r.L = 9_007_199_254_740_993; r.D = 9_007_199_254_740_992d; r.M = 0.05m; r.S = "a "; r.G = Id("ff000000"); r.K = ParityKind.Hundred; r.At = Utc(1, 1, 1); r.Day = new DateOnly(9999, 12, 31); r.Time = new TimeOnly(12, 0, 0); });
            Add(5, r => { r.I = int.MaxValue; r.J = -2; r.NI = 5; r.L = -5; r.D = inf; r.ND = inf; r.M = 1000000.01m; r.NM = -0.01m; r.S = "\U0001F600z"; r.N = "\U0001F600"; r.B = false; r.NB = true; r.G = Id("000000ff"); r.NG = r.G; r.K = ParityKind.Minus; r.NK = ParityKind.Minus; r.At = Utc(9999, 12, 31, 23, 59, 59, 999999); r.NAt = r.At; r.NDay = new DateOnly(2024, 2, 29); r.Time = new TimeOnly(9, 5, 7, 8); });
            Add(6, r => { r.I = int.MinValue + 1; r.J = 7; r.NI = 2; r.L = 4_000_000_000; r.NL = 1; r.D = -inf; r.ND = -inf; r.M = -0.05m; r.S = "�"; r.N = "a%_\\[b]"; r.B = true; r.G = Id("7fffffff"); r.K = ParityKind.One; r.At = Utc(2024, 2, 29, 12, 30, 45, 1); r.Day = new DateOnly(2024, 2, 29); r.Time = new TimeOnly(1, 2, 3, 4, 5); });
            Add(7, r => { r.I = -5; r.J = -3; r.NI = null; r.L = 100; r.D = 0.1; r.ND = 1.5; r.M = 1.50m; r.NM = 1.50m; r.S = "  pad\t "; r.N = "ß ÄÖ İ"; r.K = ParityKind.Zero; r.G = Id("80000000"); r.At = Utc(2026, 1, 1, 0, 0, 0, 1); });
            Add(8, r => { r.I = 100; r.J = 7; r.NI = 100; r.L = 3; r.NL = 3; r.D = 0.5; r.ND = null; r.M = 100m; r.NM = null; r.S = "ab0"; r.N = null; r.G = Id("00000100"); r.K = ParityKind.Hundred; r.NK = ParityKind.Hundred; });
            Add(9, r => { r.J = 11; r.D = 0.25; r.S = "\u00a0a\u2003"; r.N = "\uE000"; r.K = ParityKind.Zero; });
            Add(10, r => { r.J = 11; r.D = 0.5; r.S = "\u00a0\u3000"; r.K = ParityKind.Zero; });
            Add(11, r => { r.J = 11; r.D = 0.125; r.S = "x"; r.K = ParityKind.Zero; });
            space.CommitChanges();
        }
        using var read = Open(model);
        return (model, read.Query<ParityRow>().OrderBy(x => x.Id).ToList());
    }

    // ---- Harness ----

    private sealed record Outcome(string? Value, Exception? Error)
    {
        public bool Typed => Error?.GetType().Namespace?.StartsWith("Frelis.SPO", StringComparison.Ordinal) == true;
        public override string ToString() => Value ?? Error!.GetType().Name + ": " + Error.Message;
    }

    private static Outcome Run(Func<object?> action)
    {
        try
        {
            return new(Show(action()), null);
        }
        catch (Exception e)
        {
            return new(null, e);
        }
    }

    private static string Show(object? value) => value switch
    {
        null => "null",
        string text => "\"" + string.Concat(text.Select(c => c is >= ' ' and < (char)127 ? c.ToString() : "\\u" + ((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture))) + "\"",
        double d => (d == 0 ? 0d : d).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        DateTime t => t.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset o => o.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TimeOnly t => t.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
        DateOnly d => d.DayNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
        decimal m => (m / 1.000000000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture),
        System.Collections.IEnumerable list => "[" + string.Join(", ", list.Cast<object?>().Select(Show)) + "]",
        _ when value.GetType().Name.Contains("AnonymousType", StringComparison.Ordinal) =>
            "{" + string.Join("; ", value.GetType().GetProperties().Select(p => Show(p.GetValue(value)))) + "}",
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    // Conditions a query runs and a saved filter refuses when it is made: alias properties and the order of Guid values.
    private static readonly HashSet<string> NoSavedForm =
    [
        "CoalI == -7", "CoalI > 0", "CoalM == 0", "CoalM > 1", "AbsJ == 3", "AbsM == 2.5", "Label == alpha", "Label == ''", "Joined == '|'",
        "Product == 9", "Sign == y", "G < g", "G >= g",
    ];

    private sealed class Probe(ISpoObjectSpace space, SpoModel model, List<ParityRow> data, string provider)
    {
        public string Provider => provider;
        public bool Sqlite => provider == "SQLite";
        // SQLite and PostgreSQL order text by code point, SQL Server by UTF-16 code units.
        public IComparer<string?> TextOrder => provider == "SQL Server" ? StringComparer.Ordinal : CodePoints.Instance;
        public double Infinity => provider == "SQL Server" ? double.MaxValue : double.PositiveInfinity;
        public List<string> Failures { get; } = [];
        public List<ParityRow> Data => data;
        public IQueryable<ParityRow> Rows => space.Query<ParityRow>();

        public void Where(string name, Expression<Func<ParityRow, bool>> where, Func<ParityRow, bool>? memory = null, bool savedRefused = false)
        {
            var test = memory ?? where.Compile();
            var expected = Run(() => data.Where(test).Select(x => x.Id).ToList());
            Same(name, expected, Run(() => Rows.Where(where).ToList().Select(x => x.Id).Order().ToList()));
            var noSavedForm = NoSavedForm.Contains(name);
            SpoFilter filter;
            try
            {
                filter = SpoFilter.FromLambda<ParityRow>(where);
            }
            catch (Exception e)
            {
                if (!noSavedForm || !new Outcome(null, e).Typed)
                    Failures.Add($"{name} (FromLambda): {e.GetType().Name}: {e.Message}");
                return;
            }
            if (noSavedForm)
                Failures.Add($"{name} (FromLambda): expected a refusal, but the saved filter was made");
            var stored = Run(() => Rows.Where(filter).ToList().Select(x => x.Id).Order().ToList());
            if (savedRefused)
                IsRefused(name + " (saved filter)", stored);
            else
                Same(name + " (saved filter)", expected, stored);
            var evaluated = Run(() =>
            {
                var matches = filter.ToPredicate<ParityRow>(model, SpoExecutionContext.Create(static _ => { }));
                return data.Where(matches).Select(x => x.Id).ToList();
            });
            Same(name + " (in memory)", stored.Value is null ? expected : stored, evaluated);
        }

        public void Refused(string name, Func<IQueryable<ParityRow>, object?> query) => IsRefused(name, Run(() => query(Rows)));

        private void IsRefused(string name, Outcome actual)
        {
            if (actual.Error is not SpoQueryNotSupportedException)
                Failures.Add($"{name}: expected SPO1013 got {actual}");
        }

        // A case that is expected to run: a refusal is a failure too, so a supported expression never becomes unsupported unnoticed.
        public void Same(string name, Outcome expected, Outcome actual)
        {
            if (expected.Value != actual.Value || expected.Error?.GetType() != actual.Error?.GetType())
                Failures.Add($"{name}: expected {expected} got {actual}");
        }

        public void Select<T>(string name, Expression<Func<ParityRow, T>> select, Func<ParityRow, T>? memory = null)
        {
            var map = memory ?? select.Compile();
            Same(name, Run(() => data.Select(map).ToList()), Run(() => Rows.OrderBy(x => x.Id).Select(select).ToList()));
        }

        public void Order<T>(string name, Expression<Func<ParityRow, T>> key, IComparer<T>? comparer = null, Func<ParityRow, T>? memory = null)
        {
            var map = memory ?? key.Compile();
            var order = comparer ?? (typeof(T) == typeof(string) ? (IComparer<T>)TextOrder : Comparer<T>.Default);
            Same(name, Run(() => data.OrderBy(map, order).ThenBy(x => x.Id).Select(x => x.Id).ToList()),
                Run(() => Rows.OrderBy(key).ThenBy(x => x.Id).ToList().Select(x => x.Id).ToList()));
            Same(name + " desc", Run(() => data.OrderByDescending(map, order).ThenBy(x => x.Id).Select(x => x.Id).ToList()),
                Run(() => Rows.OrderByDescending(key).ThenBy(x => x.Id).ToList().Select(x => x.Id).ToList()));
        }

        public void Group<T>(string name, Func<IQueryable<ParityRow>, IQueryable<T>> query, Func<IEnumerable<ParityRow>, IEnumerable<T>> memory)
        {
            Same(name, Run(() => memory(data).Select(x => Show(x)).Order(StringComparer.Ordinal).ToList()),
                Run(() => query(Rows).ToList().Select(x => Show(x)).Order(StringComparer.Ordinal).ToList()));
        }

        public void Scalar(string name, Func<IQueryable<ParityRow>, object?> query, Func<IEnumerable<ParityRow>, object?> memory) =>
            Same(name, Run(() => memory(data)), Run(() => query(Rows)));
    }

    private sealed class CodePoints : IComparer<string?>
    {
        public static CodePoints Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            if (x is null || y is null)
                return (x is null ? 0 : 1) - (y is null ? 0 : 1);
            var (a, b) = (x.EnumerateRunes().GetEnumerator(), y.EnumerateRunes().GetEnumerator());
            while (true)
            {
                var (more, other) = (a.MoveNext(), b.MoveNext());
                if (!more || !other)
                    return (more ? 1 : 0) - (other ? 1 : 0);
                if (a.Current != b.Current)
                    return a.Current.CompareTo(b.Current);
            }
        }
    }

    // Runs the cases and reports every difference at once.
    private void Check(Action<Probe> cases, SpoStorageFormats? formats = null)
    {
        var (model, data) = Seed(formats);
        using var space = Open(model);
        var probe = new Probe(space, model, data, NewProvider().Name);
        cases(probe);
        Assert.True(probe.Failures.Count == 0, string.Join(Environment.NewLine, probe.Failures));
    }

    [ConformanceFact]
    public void IntegerComparisonsAndArithmetic() => Check(Integers);

    [ConformanceFact]
    public void DoubleComparisonsAndArithmetic() => Check(Doubles);

    [ConformanceFact]
    public void ScaledDecimalComparisonsAndArithmetic() => Check(Decimals);

    [ConformanceFact]
    public void TextComparisonsAndFunctions() => Check(Strings);

    [ConformanceFact]
    public void GuidBoolAndEnumComparisons() => Check(GuidsBoolsAndEnums);

    [ConformanceFact]
    public void DateAndTimeComparisonsAndParts() => Check(p =>
    {
        DatesAndTimes(p);
        var year = Utc(2026, 1, 1);
        if (p.Sqlite)
        {
            p.Where("At == 2026 + 1 tick", x => x.At == year.AddTicks(1));
            return;
        }
        // A server stores microseconds and refuses a finer constant, as it refuses to save one.
        Assert.Throws<SpoValueException>(() => p.Rows.Where(x => x.At == year.AddTicks(1)).ToList());
        Assert.Throws<SpoValueException>(() => p.Rows.Where(SpoFilter.FromLambda<ParityRow>(x => x.At == year.AddTicks(1))).ToList());
    });

    [ConformanceFact]
    public void ListsWithContains() => Check(Lists);

    // Apart from the other lists: an infinity has no JSON form, so this filter does not travel to a server.
    [ConformanceFact]
    public void AListWithAnInfinity() => Check(p =>
    {
        List<double> doubles = [-0.0, p.Infinity, 2.5];
        p.Where("doubles.Contains(D)", x => doubles.Contains(x.D));
    });

    [ConformanceFact]
    public void CoalesceAndConditionalsInAliases() => Check(Aliases);

    [ConformanceFact]
    public void AggregatesAndSingleResults() => Check(Aggregates);

    [ConformanceFact]
    public void GroupsAndDistinct() => Check(Groups);

    [ConformanceFact]
    public void DocumentedDifferences() => Check(p =>
    {
        // "A text match on a null column is false, so `!x.Note.Contains("a")` returns the rows whose `Note` is null (C# would throw)."
        Assert.Throws<NullReferenceException>(() => p.Data.Count(x => !x.N!.Contains('a')));
        Assert.Equal([3, 4, 5, 7, 8, 9, 10, 11], p.Rows.Where(x => !x.N!.Contains("a")).ToList().Select(x => x.Id).Order().ToList());

        // "an `int` `Sum` is checked against the column's type only at the end, so a sum that goes past `int.MaxValue` on the way and comes
        // back inside it is accepted here and throws in LINQ."
        Assert.Throws<OverflowException>(() => p.Data.Sum(x => x.I));
        Assert.Equal((int)p.Data.Sum(x => (long)x.I), p.Rows.Sum(x => x.I));

        // "String order is ordinal (binary)": the order of code points, which .NET's ordinal comparison of UTF-16 units does not give
        // between a character outside the BMP and one from U+E000 to U+FFFF.
        Assert.True(string.CompareOrdinal("\U0001F600", "\uFFFD") < 0);
        var ordered = p.Rows.Where(x => x.Id == 5 || x.Id == 6).OrderBy(x => x.S).ToList().Select(x => x.Id).ToList();
        if (p.Provider != "SQL Server")
            Assert.Equal([6, 5], ordered);

        // "A zero divisor produces SQL `NULL` on SQLite and a database error on PostgreSQL or SQL Server under their normal settings. The
        // in-memory predicate refuses a zero divisor with `SPO1013`."
        var zero = 0;
        Assert.Throws<DivideByZeroException>(() => p.Data.Count(x => x.I / zero != 5));
        if (p.Sqlite)
            Assert.Equal(p.Data.Count, p.Rows.Count(x => x.I / zero != 5));
        else
            Assert.ThrowsAny<Exception>(() => p.Rows.Count(x => x.I / zero != 5));
    });

    // The other stored forms of date, Guid and enum.
    [ConformanceFact]
    public void TextStorageFormats() => Check(p =>
    {
        DatesAndTimes(p);
        // "A `TextUtc` comparison is by instant, and a constant with sub-microsecond ticks makes the query fail."
        var year = Utc(2026, 1, 1);
        p.Refused("At == 2026 + 1 tick", q => q.Where(x => x.At == year.AddTicks(1)).ToList());
        var g = Id("01000000");
        p.Where("G == g", x => x.G == g);
        p.Where("G != NG", x => x.G != x.NG);
        p.Order("G", x => x.G);
        p.Order("NG", x => x.NG);
        p.Where("K == One", x => x.K == ParityKind.One);
        p.Where("NK != Zero", x => x.NK != ParityKind.Zero);
        p.Where("K == NK", x => x.K == x.NK);
        List<ParityKind?> kinds = [ParityKind.Minus, null];
        p.Where("kinds.Contains(NK)", x => kinds.Contains(x.NK));
        p.Group("by NK", q => q.GroupBy(x => x.NK).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.NK).Select(x => new { x.Key, C = x.Count() }));

        // "`SpoEnumFormat.TextPascalCase` (TY-03) orders by name"
        Assert.Empty(p.Rows.Where(x => x.K > ParityKind.Zero).ToList()); // no name sorts after "Zero"
        Assert.Equal(p.Data.OrderBy(x => x.K.ToString(), StringComparer.Ordinal).ThenBy(x => x.Id).Select(x => x.Id).ToList(),
            p.Rows.OrderBy(x => x.K).ThenBy(x => x.Id).ToList().Select(x => x.Id).ToList());
    }, new SpoStorageFormats
    {
        Decimal = SpoDecimalFormat.ScaledInteger,
        DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
        DateTime = SpoDateTimeFormat.TextUtc,
        Guid = SpoGuidFormat.TextLower,
        Enum = SpoEnumFormat.TextPascalCase,
    });

    // The default forms of decimal and DateTimeOffset do not compare in SQL on SQLite; the servers store both natively.
    [ConformanceFact]
    public void DefaultStorageFormats()
    {
        var model = new SpoModelBuilder().AddModule<ParityStoredModule>().Build(NewProvider());
        using (var seed = Open(model))
        {
            (decimal M, decimal? NM, int Hour)[] rows = [(2.50m, 2.50m, 0), (-2.50m, null, 1), (100m, 0m, 2), (0.05m, -0.01m, 3)];
            for (var i = 0; i < rows.Length; i++)
            {
                var row = seed.CreateObject<ParityStored>(i + 1);
                (row.M, row.NM, row.Off) = (rows[i].M, rows[i].NM, new DateTimeOffset(Utc(2026, 1, 1, rows[i].Hour)));
            }
            seed.CommitChanges();
        }
        using var space = Open(model);
        var data = space.Query<ParityStored>().OrderBy(x => x.Id).ToList();
        var query = space.Query<ParityStored>();
        var instant = new DateTimeOffset(Utc(2026, 1, 1, 1));
        Assert.Equal(data.Select(x => (x.M, x.NM, x.Off)).ToList(),
            query.OrderBy(x => x.Id).Select(x => new { x.M, x.NM, x.Off }).ToList().Select(x => (x.M, x.NM, x.Off)).ToList());
        if (NewProvider().Name == "SQLite")
        {
            Refused(() => query.Where(x => x.M > 0m).ToList());
            Refused(() => query.Where(x => x.M == 2.5m).ToList());
            Refused(() => query.OrderBy(x => x.M).ToList());
            Refused(() => query.Sum(x => x.M));
            Refused(() => query.GroupBy(x => x.M).Select(g => new { g.Key }).ToList());
            Refused(() => query.Select(x => new { V = x.M + 1m }).ToList());
            Refused(() => query.Where(x => x.Off == instant).ToList());
            Refused(() => query.OrderBy(x => x.Off).ToList());
            return;
        }
        Assert.Equal(data.Where(x => x.M > 0m).Select(x => x.Id).ToList(), query.Where(x => x.M > 0m).ToList().Select(x => x.Id).Order().ToList());
        Assert.Equal(data.Sum(x => x.M), query.Sum(x => x.M));
        Assert.Equal(data.OrderBy(x => x.M).Select(x => x.Id).ToList(), query.OrderBy(x => x.M).ToList().Select(x => x.Id).ToList());
        Assert.Equal(data.Where(x => x.Off == instant).Select(x => x.Id).ToList(), query.Where(x => x.Off == instant).ToList().Select(x => x.Id).ToList());
        Assert.Equal(data.OrderByDescending(x => x.Off).Select(x => x.Id).ToList(), query.OrderByDescending(x => x.Off).ToList().Select(x => x.Id).ToList());
    }

    private static void Refused(Func<object?> query) => Assert.Throws<SpoQueryNotSupportedException>(() => query());

    // PostgreSQL text holds no NUL and the SQL Server provider refuses it.
    [ConformanceFact]
    public void TextWithANulCharacterComparesWhole()
    {
        if (NulRefused)
            return;
        var model = new SpoModelBuilder().AddModule<ParityModule>().UseStorageFormats(Exact).Build(NewProvider());
        using (var seed = Open(model))
        {
            string[] texts = NulTexts;
            for (var i = 0; i < texts.Length; i++)
            {
                var row = seed.CreateObject<ParityRow>(i + 1);
                (row.S, row.At, row.Off) = (texts[i], Utc(2026, 1, 1), new DateTimeOffset(Utc(2026, 1, 1)));
            }
            seed.CommitChanges();
        }
        using var space = Open(model);
        var probe = new Probe(space, model, space.Query<ParityRow>().OrderBy(x => x.Id).ToList(), NewProvider().Name);
        probe.Where("S == a", x => x.S == "a");
        probe.Where("S != a\\0b", x => x.S != "a\0b");
        probe.Where("S contains b", x => x.S.Contains("b"));
        probe.Where("S starts a\\0", x => x.S.StartsWith("a\0", StringComparison.Ordinal));
        probe.Where("S ends \\0b", x => x.S.EndsWith("\0b", StringComparison.Ordinal));
        List<string> wanted = ["a", "a\0c"];
        probe.Where("list.Contains(S)", x => wanted.Contains(x.S));
        probe.Order("S", x => x.S, CodePoints.Instance);
        probe.Group("by S", q => q.GroupBy(x => x.S).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.S).Select(x => new { x.Key, C = x.Count() }));
        probe.Where("S.Length == 3", x => x.S.Length == 3);
        probe.Where("S.Length == 1", x => x.S.Length == 1);
        probe.Where("S.ToUpper == A\\0B", x => x.S.ToUpper() == "A\0B", x => x.S.ToUpperInvariant() == "A\0B");
        probe.Where("S.ToUpper == A", x => x.S.ToUpper() == "A", x => x.S.ToUpperInvariant() == "A");
        probe.Where("S.ToLower == a\\0b", x => x.S.ToLower() == "a\0b", x => x.S.ToLowerInvariant() == "a\0b");
        probe.Where("S.ToUpper.Length == 2", x => x.S.ToUpper().Length == 2, x => x.S.ToUpperInvariant().Length == 2);
        probe.Where("S.Trim.Length == 3", x => x.S.Trim().Length == 3);
        probe.Select("functions", x => new { x.S.Length, U = x.S.ToUpperInvariant(), L = x.S.ToLowerInvariant() });
        probe.Order("S.Length", x => x.S.Length);
        probe.Order("S.ToUpper", x => x.S.ToUpperInvariant(), CodePoints.Instance);
        probe.Group("by S.Length", q => q.GroupBy(x => x.S.Length).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.S.Length).Select(x => new { x.Key, C = x.Count() }));
        Assert.True(probe.Failures.Count == 0, string.Join(Environment.NewLine, probe.Failures));
    }

    private static readonly string[] NulTexts = ["a\0b", "a", "a\0", "a\0c", "x"];

    [ConformanceFact]
    public void ABulkStatementWithATextFunctionChangesOnlyTheRowsItMatches()
    {
        if (NulRefused)
            return;
        var model = new SpoModelBuilder().AddModule<ParityModule>().UseStorageFormats(Exact).Build(NewProvider());
        SeedTexts(model);
        using var space = Open(model);
        var rows = space.Query<ParityRow>();
        Assert.Equal(2, rows.Where(x => x.S.Length == 3).ExecuteUpdate(u => u.Set(x => x.J, 7)));
        Assert.Equal(2, rows.Where(x => x.S.Length == 1).ExecuteDelete());
        Assert.Equal([(1, 7), (3, 1), (4, 7)], Open(model).Query<ParityRow>().ToList().Select(x => (x.Id, x.J)).Order().ToList());
    }

    [ConformanceFact]
    public void AQueryFilterWithATextFunctionSeesTheWholeText()
    {
        if (NulRefused)
            return;
        SeedTexts(new SpoModelBuilder().AddModule<ParityModule>().UseStorageFormats(Exact).Build(NewProvider()));
        var filtered = new SpoModelBuilder().AddModule<ParityModule>().UseStorageFormats(Exact).UseQueryFilter(new ShortTexts()).Build(NewProvider());
        using var space = Open(filtered);

        // The rule allows texts of one character: "a\0b" is three.
        Assert.Equal([2, 5], space.Query<ParityRow>().ToList().Select(x => x.Id).Order().ToList());
    }

    private void SeedTexts(SpoModel model)
    {
        using var seed = Open(model);
        for (var i = 0; i < NulTexts.Length; i++)
        {
            var row = seed.CreateObject<ParityRow>(i + 1);
            (row.S, row.J, row.At, row.Off) = (NulTexts[i], 1, Utc(2026, 1, 1), new DateTimeOffset(Utc(2026, 1, 1)));
        }
        seed.CommitChanges();
    }

    private sealed class ShortTexts : ISpoQueryFilter
    {
        public SpoFilter? FilterFor(EntityMetadata type, SpoOperation operation, ISpoExecutionContext context) =>
            SpoFilter.FromLambda<ParityRow>(x => x.S.Length == 1);
    }

    // A server computes its own decimals: the scaled-integer setting must not rescale an operand there, also not in a bulk condition.
    [ConformanceFact]
    public void ABulkStatementWithDecimalArithmeticChangesOnlyTheRowsItMatches()
    {
        var (model, data) = Seed();
        using var space = Open(model);
        var expected = data.Where(x => x.M + 0.005m > 1m && x.M + 0.005m < 3m).Select(x => x.Id).Order().ToList();
        Assert.NotEmpty(expected);

        Assert.Equal(expected.Count, space.Query<ParityRow>().Where(x => x.M + 0.005m > 1m && x.M + 0.005m < 3m).ExecuteDelete());
        Assert.Equal(data.Select(x => x.Id).Except(expected).Order(), Open(model).Query<ParityRow>().ToList().Select(x => x.Id).Order());
    }

    // C: SQLite has no NaN, so a calculation that gives one fails there; PostgreSQL computes it and SQL Server stores no infinity.
    [ConformanceFact]
    public void ADoubleCalculationThatIsNotANumberNeverMatchesANull()
    {
        var (model, data) = Seed();
        using var space = Open(model);
        var rows = space.Query<ParityRow>();
        var zero = 0.0;
        if (NewProvider().Name == "SQLite")
        {
            NotANumber(() => rows.Where(x => x.ND - x.ND == null).ToList());
            NotANumber(() => rows.Where(x => x.D - x.D == 0).ToList());
            NotANumber(() => rows.Where(x => x.D * 0 == 0).ToList());
            NotANumber(() => rows.Where(x => x.D / x.D == 1).ToList());
            NotANumber(() => rows.Where(x => (x.ND - x.ND) + 1 == null).ToList());
            NotANumber(() => rows.Where(x => 1 - (x.D - x.D) == 1).ToList());
            NotANumber(() => rows.Where(x => (x.D - x.D) / 2 == 0).ToList());
            NotANumber(() => rows.Where(x => x.I * (x.D - x.D) == 0).ToList());
            NotANumber(() => rows.Select(x => new { V = x.D - x.D }).ToList());
            NotANumber(() => rows.OrderBy(x => x.D * 0).ToList());
            NotANumber(() => rows.GroupBy(x => x.ND - x.ND).Select(g => new { g.Key, C = g.Count() }).ToList());
            NotANumber(() => rows.Where(x => x.ND - x.ND == null).ExecuteDelete());
            NotANumber(() => rows.Where(x => x.D * 0 != 0).ExecuteUpdate(u => u.Set(x => x.J, 99)));
            var after = Open(model).Query<ParityRow>().ToList();
            Assert.Equal(data.Count, after.Count);
            Assert.DoesNotContain(after, x => x.J == 99);
        }

        // Finite values, NULL operands and calculations over int and decimal are as before.
        var finite = data.Where(x => x.Id != 5 && x.Id != 6).ToList();
        var some = rows.Where(x => x.Id != 5 && x.Id != 6);
        Assert.Equal(finite.Where(x => x.ND - x.ND == null).Select(x => x.Id), some.Where(x => x.ND - x.ND == null).ToList().Select(x => x.Id).Order());
        Assert.Equal(finite.Where(x => x.ND * 2 + 1 > 0).Select(x => x.Id), some.Where(x => x.ND * 2 + 1 > 0).ToList().Select(x => x.Id).Order());
        Assert.Equal(finite.Select(x => (double?)(x.D * 2 - x.D)), some.OrderBy(x => x.Id).Select(x => new { V = (double?)(x.D * 2 - x.D) }).ToList().Select(x => x.V));

        // The documented NULL of a zero divisor stays.
        if (NewProvider().Name == "SQLite")
        {
            double? none = null;
            Assert.Equal(data.Count, rows.Count(x => (double?)(x.D / zero) == none));
            Assert.Equal(data.Count, rows.Count(x => x.ND / zero + 1 == none));
        }
    }

    private static void NotANumber(Action statement) => Assert.Equal("SPO1262", Assert.Throws<SpoValueException>(statement).Code);

    // D: the sum and average of both infinities are NaN; over nothing or only NULLs they stay what they were.
    [ConformanceFact]
    public void TheSumAndAverageOfBothInfinitiesAreNaN()
    {
        // SQL Server stores no infinity.
        if (NewProvider().Name == "SQL Server")
            return;
        var (model, _) = Seed();
        using var space = Open(model);
        var rows = space.Query<ParityRow>();
        var both = rows.Where(x => x.Id == 5 || x.Id == 6);
        Assert.Equal(double.NaN, both.Sum(x => x.D));
        Assert.Equal(double.NaN, both.Average(x => x.D));
        Assert.Equal(double.NaN, both.Sum(x => x.ND));
        Assert.Equal(double.NaN, both.Average(x => x.ND));
        var group = both.GroupBy(x => x.Off).Select(g => new { g.Key, S = g.Sum(x => x.D), A = g.Average(x => x.D), N = g.Average(x => x.ND) }).ToList();
        Assert.All(group, g => Assert.Equal((double.NaN, double.NaN, (double?)double.NaN), (g.S, g.A, g.N)));
        Assert.NotEmpty(group);
        var none = rows.Where(x => x.J == 11).GroupBy(x => x.J).Select(g => new { S = g.Sum(x => x.ND), A = g.Average(x => x.ND) }).Single();
        Assert.Equal((0d, (double?)null), (none.S ?? 0d, none.A));
        Assert.Equal(0d, rows.Where(x => x.Id > 100).Sum(x => x.D));
        Assert.Throws<InvalidOperationException>(() => rows.Where(x => x.Id > 100).Average(x => x.D));
    }

    [ConformanceFact]
    public void ANaNOrAnInfinityThatCannotBeCarriedIsATypedError()
    {
        var (model, _) = Seed();
        using var space = Open(model);
        var rows = space.Query<ParityRow>();
        var nan = double.NaN;
        if (NewProvider().Name != "PostgreSQL")
        {
            Refused(() => rows.Where(x => x.D == double.NaN).ToList());
            Refused(() => rows.Where(x => x.ND != nan).ToList());
            Refused(() => rows.Where(x => x.D < nan).ExecuteDelete());
        }
        Refused(() => SpoFilter.FromLambda<ParityRow>(x => x.D == double.PositiveInfinity).ToJson());
        Refused(() => SpoFilter.FromLambda<ParityRow>(x => x.D > nan).ToJson());
    }

    private static void Integers(Probe p)
    {
        // integers
        p.Where("I % J == -1", x => x.I % x.J == -1);
        p.Where("I / J == -3", x => x.I / x.J == -3);
        p.Where("I % 3 < 0", x => x.I % 3 < 0);
        p.Where("I / -2 == 3", x => x.I / -2 == 3);
        p.Where("I + J > 0", x => x.I + x.J > 0);
        p.Where("NI + 1 != 5", x => x.NI + 1 != 5);
        p.Where("NI + 1 == null", x => x.NI + 1 == null);
        p.Where("!(NI + 1 > 0)", x => !(x.NI + 1 > 0));
        p.Where("NI + 1 > NI", x => x.NI + 1 > x.NI);
        p.Where("NI + 1 == NL", x => x.NI + 1L == x.NL);
        p.Where("NI + NI == NI * 2", x => x.NI + x.NI == x.NI * 2);
        p.Where("NI != NI", x => x.NI != x.NI);
        p.Where("NI == NL-ish", x => x.NL + 0L != x.NI + 0L);
        p.Where("I > 3.5", x => x.I > 3.5);
        p.Where("I == 7.0", x => x.I == 7.0);
        p.Where("L >= 9007199254740993", x => x.L >= 9_007_199_254_740_993);
        p.Where("L * 1.0 == D", x => x.L * 1.0 == x.D);
        p.Where("L + 0.0 == 2^53", x => x.L + 0.0 == 9_007_199_254_740_992d);
        p.Where("I + D > 0", x => x.I + x.D > 0);
        p.Where("I / 2.0 == 3.5", x => x.I / 2.0 == 3.5);
        p.Select("L + NI", x => new { V = x.L + x.NI });
        p.Order("I % J", x => x.I % x.J);
        p.Order("NI * -1", x => x.NI * -1);
        p.Where("(long)I * 2 > MaxValue", x => (long)x.I * 2 > int.MaxValue);
        p.Where("I + L > 0", x => x.I + x.L > 0);
        p.Where("L * J < 0", x => x.L * x.J < 0);
        p.Where("I % 100000 * J > 0", x => x.I % 100000 * x.J > 0);
        p.Where("NI % 2 != 0", x => x.NI % 2 != 0);
        p.Where("NI % 2 == -1", x => x.NI % 2 == -1);
        p.Where("!(NI * 2 <= 4)", x => !(x.NI * 2 <= 4));
        p.Where("NI + 1 == NI + 1", x => x.NI + 1 == x.NI + 1);
        p.Select("I / J, I % J", x => new { V = (int?)(x.I / x.J), R = (int?)(x.I % x.J) });
        p.Select("NI / J, NL % J, NI + L", x => new { V = x.NI / x.J, R = x.NL % x.J, S = x.NI + x.L });
        p.Order("I / J", x => (int?)(x.I / x.J));

        // Both operands are converted and both columns are int: the calculation is refused, never done as integer arithmetic.
        p.Refused("(double)I / J in Where", q => q.Where(x => (double)x.I / x.J == 3.5).ToList());
        p.Refused("(double)I / J in Select", q => q.Select(x => new { V = (double)x.I / x.J }).ToList());
        p.Refused("(double)L / J", q => q.Select(x => new { V = (double)x.L / x.J }).ToList());
        p.Refused("(double)I / J in OrderBy", q => q.OrderBy(x => (double)x.I / x.J).ToList());
        p.Refused("(double)I / J in GroupBy", q => q.GroupBy(x => (double)x.I / x.J).Select(g => new { g.Key }).ToList());
        p.Refused("(long)I * J", q => q.Where(x => (long)x.I * x.J > 0).ToList());
        p.Refused("(long)I + 1 > I", q => q.Where(x => (long)x.I + 1 > x.I).ToList());
        p.Refused("a result that may be NULL in an int", q => q.Select(x => new { V = x.I / x.J }).ToList());
    }

    private static void Doubles(Probe p)
    {
        // doubles
        p.Where("D == 0.0", x => x.D == 0.0);
        p.Where("D == -0.0", x => x.D == -0.0);
        p.Where("ND == 0.0", x => x.ND == 0.0);
        p.Where("ND < 0", x => x.ND < 0);
        p.Where("!(ND >= 0)", x => !(x.ND >= 0));
        p.Where("D + 0.2 == 0.3", x => x.D + 0.2 == 0.30000000000000004);
        p.Order("D", x => x.D);
        p.Order("ND", x => x.ND);
        // SQL Server stores no infinity; its rows hold the largest finite values there.
        if (p.Provider != "SQL Server")
        {
            p.Where("D > MaxValue", x => x.D > double.MaxValue);
            p.Where("D == +infinity", x => x.D == double.PositiveInfinity);
            p.Where("D < -MaxValue", x => x.D < -double.MaxValue);
        }
        // Rows 5 and 6 hold the infinities.
        p.Where("D - D == 0", x => x.Id != 5 && x.Id != 6 && x.D - x.D == 0);
        p.Where("ND - ND == null", x => x.Id != 5 && x.Id != 6 && x.ND - x.ND == null);
        p.Where("D * 0 == 0", x => x.Id != 5 && x.Id != 6 && x.D * 0 == 0);
        p.Where("D * 2 > D", x => x.Id != 5 && x.Id != 6 && x.D * 2 > x.D);
    }

    private static void Decimals(Probe p)
    {
        // decimals
        p.Where("M > 0", x => x.M > 0m);
        p.Where("M == 2.5", x => x.M == 2.5m);
        p.Where("M == 2.500", x => x.M == 2.500m);
        p.Where("M + 0.005 == 0.055", x => x.M + 0.005m == 0.055m, savedRefused: p.Sqlite);
        p.Where("M * 0.5 == 1.25", x => x.M * 0.5m == 1.25m, savedRefused: p.Sqlite);
        p.Where("M * M == 0.0025", x => x.M * x.M == 0.0025m, savedRefused: p.Sqlite);
        p.Where("NM != 0", x => x.NM != 0m);
        p.Where("NM + 1 == null", x => x.NM + 1m == null);
        p.Where("M == NM", x => x.M == x.NM);
        p.Where("M < NM", x => x.M < x.NM);
        p.Where("M - 0.001 < 0", x => x.M - 0.001m < 0m, savedRefused: p.Sqlite);
        p.Where("-M", x => 0m - x.M > 1m, savedRefused: p.Sqlite);
        p.Select("M", x => new { x.M, x.NM });
        p.Select("M * M", x => new { V = x.M * x.M });
        p.Select("M + 0.005", x => new { V = x.M + 0.005m });
        p.Select("M * 1.005", x => new { V = x.M * 1.005m });
        p.Order("M", x => x.M);
        p.Order("NM + M", x => x.NM + x.M);
        p.Where("M * 3 == 7.5", x => x.M * 3 == 7.5m, savedRefused: p.Sqlite);
        p.Select("M * 3, M - NM", x => new { V = x.M * 3, W = x.M - x.NM, U = (x.M * 3m) + 0.5m });
        p.Refused("a constant with more fraction digits than the column", q => q.Where(x => x.M > 0.005m).ToList());
        // SQLite takes no calculation of a decimal column with an int column; the servers compute it.
        if (p.Sqlite)
        {
            p.Refused("M * J", q => q.Where(x => x.M * x.J < 0m).ToList());
            p.Refused("M + I", q => q.Where(x => x.M + x.I > 0m).ToList());
            p.Refused("NM * I", q => q.Select(x => new { V = x.NM * x.I }).ToList());
            p.Refused("(decimal)I + M", q => q.Where(x => (decimal)x.I + x.M > 0m).ToList());
        }
        else
        {
            p.Where("M * J < 0", x => x.M * x.J < 0m);
            p.Where("M + I > 0", x => x.M + x.I > 0m);
            p.Select("NM * I", x => new { V = x.NM * x.I });
        }
    }

    private static void Strings(Probe p)
    {
        // strings
        p.Where("S == ''", x => x.S == "");
        p.Where("S == 'a'", x => x.S == "a");
        p.Where("S != 'a '", x => x.S != "a ");
        p.Where("S == 'alpha'", x => x.S == "alpha");
        p.Where("N == null", x => x.N == null);
        p.Where("N != ''", x => x.N != "");
        p.Where("S == N", x => x.S == x.N);
        p.Where("S != N", x => x.S != x.N);
        p.Where("S contains %", x => x.S.Contains('%'.ToString()));
        p.Where("N contains %_\\", x => x.N!.Contains("%_\\"), x => x.N != null && x.N.Contains("%_\\", StringComparison.Ordinal));
        p.Where("N starts a%", x => x.N!.StartsWith("a%", StringComparison.Ordinal), x => x.N != null && x.N.StartsWith("a%", StringComparison.Ordinal));
        p.Where("N ends [b]", x => x.N!.EndsWith("[b]", StringComparison.Ordinal), x => x.N != null && x.N.EndsWith("[b]", StringComparison.Ordinal));
        p.Where("!N contains a", x => !x.N!.Contains("a"), x => x.N == null || !x.N.Contains('a'));
        p.Where("S contains ''", x => x.S.Contains(""));
        p.Where("S starts ''", x => x.S.StartsWith("", StringComparison.Ordinal));
        p.Where("S ends ''", x => x.S.EndsWith("", StringComparison.Ordinal));
        p.Where("S starts A", x => x.S.StartsWith("A", StringComparison.Ordinal));
        p.Where("S ends ' '", x => x.S.EndsWith(" ", StringComparison.Ordinal));
        p.Where("S starts emoji", x => x.S.StartsWith("\U0001F600", StringComparison.Ordinal));
        p.Where("S ends z", x => x.S.EndsWith("z", StringComparison.Ordinal));
        p.Where("S.Length == 0", x => x.S.Length == 0);
        p.Where("S.Length == 3", x => x.S.Length == 3);
        p.Where("S.Length == 2", x => x.S.Length == 2);
        int? noLength = null;
        p.Where("N.Length == null", x => (int?)x.N!.Length == noLength, x => x.N == null);
        p.Where("S.ToUpper == ALPHA", x => x.Id != 7 && x.S.ToUpper() == "ALPHA", x => x.S.ToUpperInvariant() == "ALPHA");
        p.Where("S.ToLower == alpha", x => x.Id != 7 && x.S.ToLower() == "alpha", x => x.Id != 7 && x.S.ToLowerInvariant() == "alpha");
        p.Where("S.Trim == pad", x => x.S.Trim() == "pad");
        p.Where("S.Trim == a", x => x.S.Trim() == "a");
        p.Select("S.Length", x => new { V = x.S.Length });
        p.Select("S.Trim", x => new { V = x.S.Trim() });
        p.Select("N.Length", x => new { V = (int?)x.N!.Length }, x => new { V = x.N?.Length });
        p.Order("S", x => x.S);
        p.Order("N", x => x.N);
        p.Order("S.Trim", x => x.S.Trim());
        p.Order("S.Length", x => x.S.Length);
        p.Where("S.Trim.Length == 1", x => x.S.Trim().Length == 1);
        p.Where("S.Trim == ''", x => x.S.Trim() == "");
        p.Where("N.Length != 3", x => (int?)x.N!.Length != 3, x => x.N?.Length != 3);
        p.Where("!(N.Length > 2)", x => !((int?)x.N!.Length > 2), x => !(x.N?.Length > 2));
        p.Where("N.Trim != S.Trim", x => x.N!.Trim() != x.S.Trim(), x => x.N?.Trim() != x.S.Trim());
        p.Where("N.ToUpper == null", x => x.N!.ToUpper() == null, x => x.N == null);
        // Row 7 holds "ß" and "İ": the servers case such characters by their own rules (docs, "Built-in scalar functions").
        p.Where("N.ToUpper != ALPHA", x => x.Id != 7 && x.N!.ToUpper() != "ALPHA", x => x.Id != 7 && x.N?.ToUpperInvariant() != "ALPHA");
        p.Where("N.ToUpper == S.ToUpper", x => x.Id != 7 && x.N!.ToUpper() == x.S.ToUpper(), x => x.Id != 7 && x.N?.ToUpperInvariant() == x.S.ToUpperInvariant());
        if (p.Sqlite)
        {
            p.Select("S.ToUpper, N.ToLower", x => new { U = x.S.ToUpperInvariant(), L = x.N!.ToLowerInvariant() },
                x => new { U = x.S.ToUpperInvariant(), L = x.N?.ToLowerInvariant()! });
            p.Order("S.ToUpper", x => x.S.ToUpperInvariant());
        }
    }

    private static void GuidsBoolsAndEnums(Probe p)
    {
        // guid, bool, enum
        var g = Id("01000000");
        p.Where("G == g", x => x.G == g);
        p.Where("G != empty", x => x.G != Guid.Empty);
        p.Where("NG == null", x => x.NG == null);
        p.Where("NG != g", x => x.NG != g);
        p.Where("G == NG", x => x.G == x.NG);
        p.Where("G != NG", x => x.G != x.NG);
        p.Where("G < g", x => x.G < g);
        p.Where("G >= g", x => x.G >= g);
        p.Order("G", x => x.G);
        p.Order("NG", x => x.NG);
        p.Where("B", x => x.B);
        p.Where("!B", x => !x.B);
        p.Where("B == false", x => x.B == false);
        p.Where("B != true", x => x.B != true);
        p.Where("NB == true", x => x.NB == true);
        p.Where("NB != true", x => x.NB != true);
        p.Where("!(NB == false)", x => !(x.NB == false));
        p.Where("NB == B", x => x.NB == x.B);
        p.Where("NB != B", x => x.NB != x.B);
        p.Where("NB.Value", x => x.NB.HasValue && x.NB.Value);
        p.Order("B", x => x.B);
        p.Order("NB", x => x.NB);
        p.Where("K == One", x => x.K == ParityKind.One);
        p.Where("K > Zero", x => x.K > ParityKind.Zero);
        p.Where("K < One", x => x.K < ParityKind.One);
        p.Where("(int)K >= 2", x => (int)x.K >= 2);
        p.Where("K == (ParityKind)7", x => x.K == (ParityKind)7);
        p.Where("NK != Zero", x => x.NK != ParityKind.Zero);
        p.Where("NK < One", x => x.NK < ParityKind.One);
        p.Where("!(NK < One)", x => !(x.NK < ParityKind.One));
        p.Where("K == NK", x => x.K == x.NK);
        p.Where("K > NK", x => x.K > x.NK);
        p.Order("K", x => x.K);
        p.Order("NK", x => x.NK);
        p.Refused("NB.GetValueOrDefault", q => q.Where(x => x.NB.GetValueOrDefault()).ToList());
    }

    private static void DatesAndTimes(Probe p)
    {
        // dates and times
        var year = Utc(2026, 1, 1);
        p.Where("At == 2026", x => x.At == year);
        p.Where("At < 2026", x => x.At < year);
        p.Where("At > 2026", x => x.At > year);
        p.Where("NAt != 2026", x => x.NAt != year);
        p.Where("At == NAt", x => x.At == x.NAt);
        p.Where("At == 2026+1us", x => x.At == Utc(2026, 1, 1, 0, 0, 0, 1));
        p.Where("At.Year == 1969", x => x.At.Year == 1969);
        p.Where("At.Month == 12", x => x.At.Month == 12);
        p.Where("At.Day == 29", x => x.At.Day == 29);
        p.Where("At.Hour == 23", x => x.At.Hour == 23);
        p.Where("At.Minute == 59", x => x.At.Minute == 59);
        p.Where("At.Second == 59", x => x.At.Second == 59);
        p.Where("At.Date == 2025-12-31", x => x.At.Date == Utc(2025, 12, 31));
        p.Where("At.Date == 1969-12-31", x => x.At.Date == Utc(1969, 12, 31));
        p.Where("At.Date < At", x => x.At.Date < x.At);
        p.Where("NAt.Value.Year == 2025", x => x.NAt!.Value.Year == 2025, x => x.NAt?.Year == 2025);
        p.Select("At parts", x => new { x.At.Year, x.At.Month, x.At.Day, x.At.Hour, x.At.Minute, x.At.Second, x.At.Date });
        p.Order("At", x => x.At);
        p.Order("At.Date", x => x.At.Date);
        p.Order("At.Second", x => x.At.Second);
        var instant = new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.Zero);
        p.Where("Off == instant", x => x.Off == instant);
        p.Where("Off == other offset", x => x.Off == instant.ToOffset(TimeSpan.FromHours(-5)));
        p.Where("Off < instant", x => x.Off < instant);
        p.Where("Off >= instant", x => x.Off >= instant);
        p.Where("NOff != instant", x => x.NOff != instant);
        p.Where("Off == NOff", x => x.Off == x.NOff);
        p.Order("Off", x => x.Off);
        p.Order("NOff", x => x.NOff);
        var day = new DateOnly(2026, 1, 1);
        p.Where("Day < 2026", x => x.Day < day);
        p.Where("Day >= 2026", x => x.Day >= day);
        p.Where("NDay != day", x => x.NDay != day);
        p.Where("Day == NDay", x => x.Day == x.NDay);
        p.Where("Day < NDay", x => x.Day < x.NDay);
        p.Where("Day.Year == 1", x => x.Day.Year == 1);
        p.Where("Day.Month == 2", x => x.Day.Month == 2);
        p.Where("Day.Day == 31", x => x.Day.Day == 31);
        p.Select("Day parts", x => new { x.Day, x.Day.Year, x.Day.Month, DayOfMonth = x.Day.Day });
        p.Order("Day", x => x.Day);
        p.Order("NDay", x => x.NDay);
        var noon = new TimeOnly(12, 0, 0);
        p.Where("Time == noon", x => x.Time == noon);
        p.Where("Time > noon", x => x.Time > noon);
        p.Where("Time <= noon", x => x.Time <= noon);
        p.Where("NTime != noon", x => x.NTime != noon);
        p.Where("Time == NTime", x => x.Time == x.NTime);
        p.Where("Time < NTime", x => x.Time < x.NTime);
        p.Where("Time.Hour == 23", x => x.Time.Hour == 23);
        p.Where("Time.Minute == 2", x => x.Time.Minute == 2);
        p.Where("Time.Second == 59", x => x.Time.Second == 59);
        p.Select("Time parts", x => new { x.Time, x.Time.Hour, x.Time.Minute, x.Time.Second });
        p.Order("Time", x => x.Time);
        p.Where("NAt.Year != 2025", x => x.NAt!.Value.Year != 2025, x => x.NAt?.Year != 2025);
        int? noYear = null;
        p.Where("NAt.Year == null", x => (int?)x.NAt!.Value.Year == noYear, x => x.NAt == null);
    }

    private static void Lists(Probe p)
    {
        var g = Id("01000000");
        var year = Utc(2026, 1, 1);
        var day = new DateOnly(2026, 1, 1);
        var noon = new TimeOnly(12, 0, 0);
        var instant = new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.Zero);
        // Contains over lists
        List<int?> ints = [7, null, 100];
        p.Where("ints.Contains(NI)", x => ints.Contains(x.NI));
        p.Where("!ints.Contains(NI)", x => !ints.Contains(x.NI));
        p.Where("[1,null].Contains(NI)", x => new int?[] { 1, null }.Contains(x.NI));
        List<int> empty = [];
        p.Where("empty.Contains(I)", x => empty.Contains(x.I));
        p.Where("!empty.Contains(NI ?)", x => !new List<int?>().Contains(x.NI));
        List<long> longs = [-7, 4_000_000_000, 9_007_199_254_740_993];
        p.Where("longs.Contains(L)", x => longs.Contains(x.L));
        List<double> doubles = [-0.0, 2.5];
        p.Where("doubles.Contains(D)", x => doubles.Contains(x.D));
        List<decimal?> decimals = [2.5m, 0m, null];
        p.Where("decimals.Contains(NM)", x => decimals.Contains(x.NM));
        List<decimal> fine = [2.500m, 0.05m];
        p.Where("fine.Contains(M)", x => fine.Contains(x.M));
        List<string?> texts = ["a", "a ", "ALPHA", "", null];
        p.Where("texts.Contains(N)", x => texts.Contains(x.N));
        p.Where("!texts.Contains(S)", x => !texts.Contains(x.S));
        List<Guid?> guids = [g, null];
        p.Where("guids.Contains(NG)", x => guids.Contains(x.NG));
        List<ParityKind?> kinds = [ParityKind.Minus, null];
        p.Where("kinds.Contains(NK)", x => kinds.Contains(x.NK));
        List<bool?> bools = [false, null];
        p.Where("bools.Contains(NB)", x => bools.Contains(x.NB));
        List<DateTime> moments = [year, Utc(1, 1, 1)];
        p.Where("moments.Contains(At)", x => moments.Contains(x.At));
        List<DateOnly> days = [day];
        p.Where("days.Contains(Day)", x => days.Contains(x.Day));
        List<TimeOnly> times = [noon];
        p.Where("times.Contains(Time)", x => times.Contains(x.Time));
        List<DateTimeOffset> instants = [instant.ToOffset(TimeSpan.FromHours(3))];
        p.Where("instants.Contains(Off)", x => instants.Contains(x.Off));
    }

    private static void Aliases(Probe p)
    {
        // coalesce and conditionals (aliases)
        p.Where("CoalI == -7", x => x.CoalI == -7);
        p.Where("CoalI > 0", x => x.CoalI > 0);
        p.Where("AbsJ == 3", x => x.AbsJ == 3);
        p.Where("Label == alpha", x => x.Label == "alpha");
        p.Where("Label == ''", x => x.Label == "");
        p.Where("Joined == '|'", x => x.Joined == "|");
        p.Where("Sign == y", x => x.Sign == "y");
        p.Where("IsPositive", x => x.IsPositive);
        p.Where("!IsPositive", x => !x.IsPositive);
        p.Where("Product == 9", x => x.Product == 9);
        p.Select("aliases", x => new { x.CoalI, x.AbsJ, x.Label, x.Joined, x.Sign, x.IsPositive, x.Product });
        p.Order("CoalI", x => x.CoalI);
        p.Order("Label", x => x.Label);
        p.Order("Joined", x => x.Joined);
        p.Order("IsPositive", x => x.IsPositive);
        p.Where("CoalM == 0", x => x.CoalM == 0m);
        p.Where("CoalM > 1", x => x.CoalM > 1m);
        p.Where("AbsM == 2.5", x => x.AbsM == 2.5m);
        p.Select("CoalM, AbsM", x => new { x.CoalM, x.AbsM });
        p.Order("CoalM", x => x.CoalM);
        p.Order("AbsM", x => x.AbsM);
    }

    private static void Aggregates(Probe p)
    {
        // aggregates, also over nothing and only nulls
        foreach (var (set, id) in new (string, int)[] { ("all", 0), ("none", -1), ("nulls", 4), ("some", -2) })
        {
            IQueryable<ParityRow> Q(IQueryable<ParityRow> q) => id == 0 ? q : id == -2 ? q.Where(x => x.Id != 4 && x.Id != 5 && x.Id != 6) : q.Where(x => x.Id == id);
            IEnumerable<ParityRow> M(IEnumerable<ParityRow> q) => id == 0 ? q : id == -2 ? q.Where(x => x.Id != 4 && x.Id != 5 && x.Id != 6) : q.Where(x => x.Id == id);
            p.Scalar(set + " Count", q => Q(q).Count(), q => M(q).Count());
            p.Scalar(set + " Any NI>0", q => Q(q).Any(x => x.NI > 0), q => M(q).Any(x => x.NI > 0));
            p.Scalar(set + " All NI>0", q => Q(q).All(x => x.NI > 0), q => M(q).All(x => x.NI > 0));
            if (set != "all")
                p.Scalar(set + " Sum I", q => Q(q).Sum(x => x.I), q => M(q).Sum(x => x.I));
            p.Scalar(set + " Sum NI", q => Q(q).Sum(x => x.NI), q => M(q).Sum(x => x.NI));
            p.Scalar(set + " Sum L", q => Q(q).Sum(x => x.L), q => M(q).Sum(x => x.L));
            if (set != "all")
                p.Scalar(set + " Sum D", q => Q(q).Sum(x => x.D), q => M(q).Sum(x => x.D));
            if (set != "all")
                p.Scalar(set + " Sum ND", q => Q(q).Sum(x => x.ND), q => M(q).Sum(x => x.ND));
            p.Scalar(set + " Sum M", q => Q(q).Sum(x => x.M), q => M(q).Sum(x => x.M));
            p.Scalar(set + " Sum NM", q => Q(q).Sum(x => x.NM), q => M(q).Sum(x => x.NM));
            p.Scalar(set + " Min I", q => Q(q).Min(x => x.I), q => M(q).Min(x => x.I));
            p.Scalar(set + " Max NI", q => Q(q).Max(x => x.NI), q => M(q).Max(x => x.NI));
            p.Scalar(set + " Min D", q => Q(q).Min(x => x.D), q => M(q).Min(x => x.D));
            p.Scalar(set + " Max ND", q => Q(q).Max(x => x.ND), q => M(q).Max(x => x.ND));
            p.Scalar(set + " Min M", q => Q(q).Min(x => x.M), q => M(q).Min(x => x.M));
            p.Scalar(set + " Max NM", q => Q(q).Max(x => x.NM), q => M(q).Max(x => x.NM));
            p.Scalar(set + " Avg I", q => Q(q).Average(x => x.I), q => M(q).Average(x => x.I));
            p.Scalar(set + " Avg NI", q => Q(q).Average(x => x.NI), q => M(q).Average(x => x.NI));
            if (set != "all")
                p.Scalar(set + " Avg D", q => Q(q).Average(x => x.D), q => M(q).Average(x => x.D));
            p.Scalar(set + " Avg M", q => Q(q).Average(x => x.M), q => M(q).Average(x => x.M));
            p.Scalar(set + " Avg NM", q => Q(q).Average(x => x.NM), q => M(q).Average(x => x.NM));
            p.Scalar(set + " Min At", q => Q(q).Min(x => x.At), q => M(q).Min(x => x.At));
            p.Scalar(set + " Max NAt", q => Q(q).Max(x => x.NAt), q => M(q).Max(x => x.NAt));
            p.Scalar(set + " Max Off", q => Q(q).Max(x => x.Off), q => M(q).Max(x => x.Off));
            p.Scalar(set + " Min NOff", q => Q(q).Min(x => x.NOff), q => M(q).Min(x => x.NOff));
            p.Scalar(set + " Min Day", q => Q(q).Min(x => x.Day), q => M(q).Min(x => x.Day));
            p.Scalar(set + " Max NDay", q => Q(q).Max(x => x.NDay), q => M(q).Max(x => x.NDay));
            p.Scalar(set + " Max Time", q => Q(q).Max(x => x.Time), q => M(q).Max(x => x.Time));
            p.Scalar(set + " Min NTime", q => Q(q).Min(x => x.NTime), q => M(q).Min(x => x.NTime));
            p.Scalar(set + " Max CoalI", q => Q(q).Max(x => x.CoalI), q => M(q).Max(x => x.CoalI));
        }

        // First, Last, Single, ElementAt, Skip and Take over a key with NULLs.
        p.Scalar("First by NI", q => q.OrderBy(x => x.NI).ThenBy(x => x.Id).First().Id, q => q.OrderBy(x => x.NI).ThenBy(x => x.Id).First().Id);
        p.Scalar("Last by NI", q => q.OrderBy(x => x.NI).ThenBy(x => x.Id).Last().Id, q => q.OrderBy(x => x.NI).ThenBy(x => x.Id).Last().Id);
        p.Scalar("ElementAt by NM", q => q.OrderBy(x => x.NM).ThenBy(x => x.Id).ElementAt(8).Id, q => q.OrderBy(x => x.NM).ThenBy(x => x.Id).ElementAt(8).Id);
        p.Scalar("Skip Take by NI desc", q => q.OrderByDescending(x => x.NI).ThenBy(x => x.Id).Skip(2).Take(4).ToList().Select(x => x.Id).ToList(),
            q => q.OrderByDescending(x => x.NI).ThenBy(x => x.Id).Skip(2).Take(4).Select(x => x.Id).ToList());
        p.Scalar("Single NI == 5", q => q.Single(x => x.NI == 5).Id, q => q.Single(x => x.NI == 5).Id);
        p.Scalar("Single of several", q => q.Single(x => x.NI == null).Id, q => q.Single(x => x.NI == null).Id);
        p.Scalar("FirstOrDefault of none", q => q.FirstOrDefault(x => x.NI == 12345)?.Id, q => q.FirstOrDefault(x => x.NI == 12345)?.Id);
    }

    private static void Groups(Probe p)
    {
        // groups
        p.Group("by I%3", q => q.GroupBy(x => x.I % 3).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.I % 3).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by NB", q => q.GroupBy(x => x.NB).Select(x => new { x.Key, C = x.Count(), S = x.Sum(y => y.NI), Min = x.Min(y => y.NI), Max = x.Max(y => y.D), A = x.Average(y => y.NI) }), q => q.GroupBy(x => x.NB).Select(x => new { x.Key, C = x.Count(), S = x.Sum(y => y.NI), Min = x.Min(y => y.NI), Max = x.Max(y => y.D), A = x.Average(y => y.NI) }));
        p.Group("by S", q => q.GroupBy(x => x.S).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.S).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by N", q => q.GroupBy(x => x.N).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.N).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by N.ToUpper", q => q.GroupBy(x => x.N!.ToUpperInvariant()).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.N?.ToUpperInvariant()).Select(x => new { Key = x.Key!, C = x.Count() }));
        p.Group("by S.Length", q => q.GroupBy(x => x.S.Length).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.S.Length).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by ND", q => q.GroupBy(x => x.ND).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.ND).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by D - D", q => q.Where(x => x.Id != 5 && x.Id != 6).GroupBy(x => x.ND - x.ND).Select(x => new { x.Key, C = x.Count() }), q => q.Where(x => x.Id != 5 && x.Id != 6).GroupBy(x => x.ND - x.ND).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by M", q => q.GroupBy(x => x.M).Select(x => new { x.Key, C = x.Count(), S = x.Sum(y => y.NM), A = x.Average(y => y.M) }), q => q.GroupBy(x => x.M).Select(x => new { x.Key, C = x.Count(), S = x.Sum(y => y.NM), A = x.Average(y => y.M) }));
        p.Group("by K", q => q.GroupBy(x => x.K).Select(x => new { x.Key, C = x.Count(), M = x.Max(y => y.At) }), q => q.GroupBy(x => x.K).Select(x => new { x.Key, C = x.Count(), M = x.Max(y => y.At) }));
        p.Group("by NK", q => q.GroupBy(x => x.NK).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.NK).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by G,B", q => q.GroupBy(x => new { x.G, x.B }).Select(x => new { x.Key.G, x.Key.B, C = x.Count() }), q => q.GroupBy(x => new { x.G, x.B }).Select(x => new { x.Key.G, x.Key.B, C = x.Count() }));
        p.Group("by At.Year", q => q.GroupBy(x => x.At.Year).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.At.Year).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by At.Date", q => q.GroupBy(x => x.At.Date).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.At.Date).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by Off", q => q.GroupBy(x => x.Off).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.Off).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by NDay", q => q.GroupBy(x => x.NDay).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.NDay).Select(x => new { x.Key, C = x.Count() }));
        p.Group("by CoalI", q => q.GroupBy(x => x.CoalI).Select(x => new { x.Key, C = x.Count() }), q => q.GroupBy(x => x.CoalI).Select(x => new { x.Key, C = x.Count() }));
        p.Group("having avg", q => q.GroupBy(x => x.B).Where(x => x.Average(y => y.I) > 1).Select(x => new { x.Key }), q => q.GroupBy(x => x.B).Where(x => x.Average(y => y.I) > 1).Select(x => new { x.Key }));
        p.Group("having max NI null", q => q.GroupBy(x => x.J).Where(x => x.Max(y => y.NI) == null).Select(x => new { x.Key }), q => q.GroupBy(x => x.J).Where(x => x.Max(y => y.NI) == null).Select(x => new { x.Key }));
        p.Group("having sum NI == 0", q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NI) == 0).Select(x => new { x.Key }), q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NI) == 0).Select(x => new { x.Key }));
        p.Group("having sum NI < 1", q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NI) < 1).Select(x => new { x.Key }), q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NI) < 1).Select(x => new { x.Key }));
        p.Group("having sum NI != 0", q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NI) != 0).Select(x => new { x.Key }), q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NI) != 0).Select(x => new { x.Key }));
        p.Group("having sum NM == 0", q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NM) == 0m).Select(x => new { x.Key }), q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.NM) == 0m).Select(x => new { x.Key }));
        p.Scalar("order by sum NI", q => q.GroupBy(x => x.J).OrderBy(x => x.Sum(y => y.NI)).ThenBy(x => x.Key).Select(x => new { x.Key }).ToList().Select(x => x.Key).ToList(),
            q => q.GroupBy(x => x.J).OrderBy(x => x.Sum(y => y.NI)).ThenBy(x => x.Key).Select(x => x.Key).ToList());
        p.Scalar("order by sum NM desc", q => q.GroupBy(x => x.J).Select(x => new { x.Key, T = x.Sum(y => y.NM) }).OrderByDescending(x => x.T).ThenBy(x => x.Key).ToList().Select(x => (x.Key + ":" + (x.T ?? 0m).ToString("F2", System.Globalization.CultureInfo.InvariantCulture))).ToList(),
            q => q.GroupBy(x => x.J).Select(x => new { x.Key, T = x.Sum(y => y.NM) }).OrderByDescending(x => x.T).ThenBy(x => x.Key).Select(x => (x.Key + ":" + (x.T ?? 0m).ToString("F2", System.Globalization.CultureInfo.InvariantCulture))).ToList());
        p.Scalar("where sum after select", q => q.GroupBy(x => x.J).Select(x => new { T = x.Sum(y => y.NI) }).Where(x => x.T == 0).Count(),
            q => q.GroupBy(x => x.J).Select(x => new { T = x.Sum(y => y.NI) }).Where(x => x.T == 0).Count());
        p.Scalar("count groups with sum NI 0", q => q.GroupBy(x => x.J).Count(g => g.Sum(y => y.NI) == 0), q => q.GroupBy(x => x.J).Count(g => g.Sum(y => y.NI) == 0));
        p.Group("sum, min, max, avg of an all-NULL group", q => q.GroupBy(x => x.J).Select(x => new { x.Key, S = x.Sum(y => y.NL), Lo = x.Min(y => y.NI), Hi = x.Max(y => y.NI), A = x.Average(y => y.NI) }),
            q => q.GroupBy(x => x.J).Select(x => new { x.Key, S = x.Sum(y => y.NL), Lo = x.Min(y => y.NI), Hi = x.Max(y => y.NI), A = x.Average(y => y.NI) }));
        p.Group("having sum I > 0", q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.I) > 0).Select(x => new { x.Key }), q => q.GroupBy(x => x.J).Where(x => x.Sum(y => y.I) > 0).Select(x => new { x.Key }));
        p.Group("distinct ND", q => q.Select(x => new { x.ND }).Distinct(), q => q.Select(x => new { x.ND }).Distinct());
        p.Group("distinct S", q => q.Select(x => new { x.S }).Distinct(), q => q.Select(x => new { x.S }).Distinct());
        p.Group("distinct NI, B", q => q.Select(x => new { x.NI, x.B }).Distinct(), q => q.Select(x => new { x.NI, x.B }).Distinct());
        p.Scalar("distinct count NB", q => q.Select(x => new { x.NB }).Distinct().Count(), q => q.Select(x => new { x.NB }).Distinct().Count());
    }
}
