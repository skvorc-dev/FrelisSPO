#pragma warning disable SPO0090 // some tests commit once per case on purpose: a refused case must be a commit of its own
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Abstractions.Updates;
using Frelis.SPO.Core.Audit;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Protection;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum VrtColor
{
    Zero = 0,
    One = 1,
    Negative = -5,
    Largest = int.MaxValue,
}

public enum VrtWide : long
{
    None = 0,
    Smallest = long.MinValue,
    Largest = long.MaxValue,
}

[Flags]
public enum VrtBits : byte
{
    None = 0,
    A = 1,
    B = 2,
    C = 4,
}

[SpoValueType]
public readonly record struct VrtSpot(
    [property: SpoField(1)] double X,
    [property: SpoField(2)] string? Label,
    [property: SpoField(3), SpoPrecision(18, 4)] decimal Amount);

[SpoEntity("0199c2a0-7000-7000-8000-0000000005a1")]
public partial class VrtItem : SPOBaseObject
{
    [SpoField(1)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(2)] public bool? MaybeFlag { get => field; set => SetPropertyValue(nameof(MaybeFlag), ref field, value); }
    [SpoField(3)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(4)] public long Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(5)] public double Real { get => field; set => SetPropertyValue(nameof(Real), ref field, value); }
    [SpoField(6)] public double? MaybeReal { get => field; set => SetPropertyValue(nameof(MaybeReal), ref field, value); }
    [SpoField(7), SpoPrecision(18, 6)] public decimal Money { get => field; set => SetPropertyValue(nameof(Money), ref field, value); }
    [SpoField(8)] public string Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); } = "";
    [SpoField(9)] public string? OptText { get => field; set => SetPropertyValue(nameof(OptText), ref field, value); }
    [SpoField(10)] public Guid Unique { get => field; set => SetPropertyValue(nameof(Unique), ref field, value); }
    [SpoField(11)] public Guid? MaybeUnique { get => field; set => SetPropertyValue(nameof(MaybeUnique), ref field, value); }
    [SpoField(12)] public DateTime Moment { get => field; set => SetPropertyValue(nameof(Moment), ref field, value); } = DateTime.UnixEpoch;
    [SpoField(13)] public DateTime? MaybeMoment { get => field; set => SetPropertyValue(nameof(MaybeMoment), ref field, value); }
    [SpoField(14)] public DateTimeOffset Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); } = DateTimeOffset.UnixEpoch;
    [SpoField(15)] public DateOnly Day { get => field; set => SetPropertyValue(nameof(Day), ref field, value); }
    [SpoField(16)] public TimeOnly Time { get => field; set => SetPropertyValue(nameof(Time), ref field, value); }
    [SpoField(17)] public byte[]? Bytes { get => field; set => SetPropertyValue(nameof(Bytes), ref field, value); }
    [SpoField(18)] public VrtColor Color { get => field; set => SetPropertyValue(nameof(Color), ref field, value); }
    [SpoField(19)] public VrtWide Wide { get => field; set => SetPropertyValue(nameof(Wide), ref field, value); }
    [SpoField(20)] public VrtBits Bits { get => field; set => SetPropertyValue(nameof(Bits), ref field, value); }
    [SpoField(21)] public VrtSpot Spot { get => field; set => SetPropertyValue(nameof(Spot), ref field, value); }
    [SpoField(22)] public VrtSpot? MaybeSpot { get => field; set => SetPropertyValue(nameof(MaybeSpot), ref field, value); }
}

[SpoEntity("0199c2a0-7000-7000-8000-0000000005a2")]
public partial class VrtHolder : SPOBaseObject
{
    [SpoField(1), SpoAssociation("VrtHolder-Item")] public partial VrtItem? Item { get; set; }
    [SpoField(2)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }

    protected override void OnSavingServer(SpoSavingContext save)
    {
        if (Note == "hook")
            Note = "a\ud800";
    }
}

/// <summary>Decimals at sizes <see cref="VrtItem"/> cannot hold: a wide declared size and no declared size (not on SQL Server).</summary>
[SpoEntity("0199c2a0-7000-7000-8000-0000000005a3")]
public partial class VrtWideDecimal : SPOBaseObject
{
    [SpoField(1), SpoPrecision(28, 10)] public decimal Declared { get => field; set => SetPropertyValue(nameof(Declared), ref field, value); }
}

[SpoEntity("0199c2a0-7000-7000-8000-0000000005a4")]
public partial class VrtFreeDecimal : SPOBaseObject
{
    [SpoField(1)] public decimal Free { get => field; set => SetPropertyValue(nameof(Free), ref field, value); }
}

[SpoEntity("0199c2a0-7000-7000-8000-0000000005a5")]
public partial class VrtSecret : SPOBaseObject
{
    [SpoField(1), SpoPrivacy] public string? Text { get => field; set => SetPropertyValue(nameof(Text), ref field, value); }
    [SpoField(2), SpoPrivacy] public double? Real { get => field; set => SetPropertyValue(nameof(Real), ref field, value); }
    [SpoField(3), SpoPrivacy] public decimal? Money { get => field; set => SetPropertyValue(nameof(Money), ref field, value); }
    [SpoField(4), SpoPrivacy] public DateTime? Moment { get => field; set => SetPropertyValue(nameof(Moment), ref field, value); }
    [SpoField(5), SpoPrivacy] public DateTimeOffset? Stamp { get => field; set => SetPropertyValue(nameof(Stamp), ref field, value); }
    [SpoField(6), SpoPrivacy] public byte[]? Bytes { get => field; set => SetPropertyValue(nameof(Bytes), ref field, value); }
}

[SpoEntity("0199c2a0-7000-7000-8000-0000000005a9")]
public partial class VrtKeyed : SPOLiteObject<string>;

[SpoEntity("0199c2a0-7000-7000-8000-0000000005aa")]
public partial class VrtForeign : SPOBaseObject
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(2), SpoMaxLength(40)] public string Short { get => field; set => SetPropertyValue(nameof(Short), ref field, value); } = "";
    [SpoField(3)] public string Long { get => field; set => SetPropertyValue(nameof(Long), ref field, value); } = "";
}

public sealed class ValueRoundTripForeignModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VrtForeign.SpoMetadata];
}

public sealed class ValueRoundTripModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VrtItem.SpoMetadata, VrtHolder.SpoMetadata, VrtKeyed.SpoMetadata];
}

public sealed class ValueRoundTripWideModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VrtWideDecimal.SpoMetadata];
}

public sealed class ValueRoundTripFreeModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VrtFreeDecimal.SpoMetadata];
}

public sealed class ValueRoundTripSecretModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [VrtSecret.SpoMetadata];
}

/// <summary>
/// Every value an application can assign to a persistent property comes back exactly, or is refused with a typed error before anything is
/// written, on every way in and out. Values are compared by ticks and kind (site: "A kept value follows the storage rules of the model's date
/// format, and nothing is rounded"), by the bits of a double (the sign of a zero aside), by the UTF-16 units of a string and by the bytes of an array. The only
/// normalization relied on is that a decimal with a declared size reads back with the declared scale (site/existing-databases.md: "values read
/// back carry the declared scale").
/// </summary>
public abstract class ValueRoundTripTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private const string Standard = "standard";
    private const string OtherFormats = "other";

    private static readonly byte[] RootKey = [.. Enumerable.Range(21, 32).Select(i => (byte)i)];

    private sealed class FixedRoot : ISpoTenantKeyProvider
    {
        public byte[]? GetRootKey(Guid tenantId) => (byte[])RootKey.Clone();

        public ValueTask<byte[]?> GetRootKeyAsync(Guid tenantId, CancellationToken cancellationToken = default) => ValueTask.FromResult<byte[]?>((byte[])RootKey.Clone());
    }

    private readonly bool remote = fixture.IsRemote;

    private bool SqlServer => NewProvider().Name == "SQL Server";

    private bool Sqlite => Db.StoresTimeAsText;

    // ---- cases -----------------------------------------------------------------------------------------------------------------------

    /// <summary>One value for one property, with the code of the refusal expected for it, or null when it must come back unchanged.</summary>
    private abstract class Case
    {
        public required string Label { get; init; }

        public required PropertyInfo Property { get; init; }

        public string? Refusal { get; init; }

        public abstract object? Value { get; }

        public void Assign(VrtItem item) => Property.SetValue(item, Value);

        public object? Read(VrtItem item) => Property.GetValue(item);

        /// <summary><c>ExecuteUpdate</c> of the row with a captured value, or with the value as a constant of the expression tree.</summary>
        public abstract int Update(ISpoObjectSpace space, Guid id, bool constant);

        public abstract object? Project(ISpoObjectSpace space, Guid id);

        public abstract object? GroupKey(ISpoObjectSpace space, Guid id);

        public override string ToString() => $"{Property.Name} = {Label}";
    }

    private sealed class Case<T>(Expression<Func<VrtItem, T>> property, T value) : Case
    {
        public override object? Value => value;

        public override int Update(ISpoObjectSpace space, Guid id, bool constant)
        {
            var rows = space.Query<VrtItem>().Where(x => x.Id == id);
            if (!constant)
                return rows.ExecuteUpdate(s => s.Set(property, value));
            var inline = Expression.Lambda<Func<VrtItem, T>>(Expression.Constant(value, typeof(T)), property.Parameters);
            return rows.ExecuteUpdate(s => s.Set(property, inline));
        }

        public override object? Project(ISpoObjectSpace space, Guid id) => space.Query<VrtItem>().Where(x => x.Id == id).Select(property).Single();

        public override object? GroupKey(ISpoObjectSpace space, Guid id) =>
            space.Query<VrtItem>().Where(x => x.Id == id).GroupBy(property).Select(g => g.Key).Single();
    }

    private IEnumerable<Case> Of<T>(Expression<Func<VrtItem, T>> property, params (string Label, T Value)[] values) =>
        Of(property, null, values);

    private IEnumerable<Case> Of<T>(Expression<Func<VrtItem, T>> property, string? refusal, params (string Label, T Value)[] values) =>
        values.Select(v => (Case)new Case<T>(property, v.Value)
        {
            Label = v.Label,
            Property = (PropertyInfo)((MemberExpression)property.Body).Member,
            Refusal = refusal,
        });

    private static DateTime Utc(long ticks) => new(ticks, DateTimeKind.Utc);

    private List<Case> Cases(string formats)
    {
        var text = formats == OtherFormats;
        // A time column that keeps microseconds only: a native timestamp type, or the UTC text format.
        var micro = Db.TimestampResolutionTicks > 1 || text;
        // An offset is kept only by the round-trip text format; elsewhere a non-zero offset is refused, never dropped.
        var offsetRefusal = text || !Db.StoresTimeAsText ? "SPO1018" : null;
        var nulRefusal = NulRefused ? "SPO1026" : null;
        var day = new DateTime(2026, 6, 15, 13, 14, 15, DateTimeKind.Utc);
        var longText = new string('x', 100_000) + "end";

        List<Case> cases =
        [
            .. Of(x => x.Flag, ("true", true), ("false", false)),
            .. Of(x => x.MaybeFlag, ("null", null), ("true", true), ("false", false)),
            .. Of(x => x.Number, ("0", 0), ("-1", -1), ("min", int.MinValue), ("max", int.MaxValue)),
            .. Of(x => x.Big, ("min", long.MinValue), ("max", long.MaxValue), ("2^53+1", 9007199254740993L), ("-(2^53+1)", -9007199254740993L)),
            .. Of(x => x.Real, ("0", 0d), ("0.1", 0.1), ("pi", Math.PI), ("2^53", 9007199254740992d), ("1e300", 1e300), ("max", double.MaxValue), ("lowest", double.MinValue),
                ("smallest normal", 2.2250738585072014E-308)),
            .. Of(x => x.MaybeReal, ("null", null), ("0", 0d), ("-2.5", -2.5)),
            .. Of(x => x.Money, ("0", 0m), ("smallest", 0.000001m), ("-smallest", -0.000001m), ("largest", 999999999999.999999m),
                ("-largest", -999999999999.999999m), ("1.5", 1.5m)),
            .. Of(x => x.Money, "SPO1039", ("seven fraction digits", 0.0000001m), ("thirteen integer digits", 1_000_000_000_000m), ("decimal.MaxValue", decimal.MaxValue)),
            .. Of(x => x.Text, ("empty", ""), ("one space", " "), ("trailing spaces", "x   "), ("leading spaces", "   x"), ("tab", "\t"),
                ("CR LF", "a\r\nb"), ("CR", "a\rb"), ("LF at the end", "a\n"), ("composed", "\u00e9"), ("decomposed", "e\u0301"),
                ("outside the BMP", "\U0001F600\U0001D11E"), ("replacement character", "\uFFFD"), ("byte order mark", "\uFEFFa"),
                ("non-characters", "\uFFFE\uFFFF"), ("digits", "  0123  "), ("exponent", "1e5"), ("null word", "null"),
                ("quotes and comment", "'; DROP TABLE \"VrtItem\"; --"), ("placeholder", "{0} $p0 @p0"), ("backslash", "a\\nb\\"), ("long", longText)),
            .. Of(x => x.Text, nulRefusal, ("NUL inside", "a\0b"), ("NUL alone", "\0"), ("NUL at the end", "a\0")),
            .. Of(x => x.OptText, ("null", null), ("empty", ""), ("space", " ")),
            .. Of(x => x.Text, "SPO1317", ("high surrogate alone", "a\ud800b"), ("low surrogate alone", "\udc00"), ("cut pair at the end", "x\ud83d"),
                ("pair in the wrong order", "\udc00\ud800"), ("good pair then a lone one", "\U0001F600\ud800")),
            .. Of(x => x.OptText, "SPO1317", ("lone surrogate", "\udfff")),
            .. Of(x => x.Unique, ("empty", Guid.Empty), ("all bits", new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff")), ("mixed", new Guid("00112233-4455-6677-8899-aabbccddeeff"))),
            .. Of(x => x.MaybeUnique, ("null", null), ("empty", Guid.Empty)),
            .. Of(x => x.Moment, ("min", Utc(0)), ("max microsecond", Utc(DateTime.MaxValue.Ticks - 9)), ("one microsecond", Utc(day.Ticks + 10)),
                ("1582", new DateTime(1582, 10, 10, 0, 0, 0, DateTimeKind.Utc)), ("1899", new DateTime(1899, 12, 31, 23, 59, 59, DateTimeKind.Utc))),
            .. Of(x => x.Moment, micro ? "SPO1022" : null, ("one tick", Utc(day.Ticks + 1)), ("max", Utc(DateTime.MaxValue.Ticks))),
            .. Of(x => x.Moment, "SPO1007", ("local", new DateTime(2026, 6, 15, 13, 14, 15, DateTimeKind.Local)),
                ("unspecified", new DateTime(2026, 6, 15, 13, 14, 15, DateTimeKind.Unspecified)), ("default", default(DateTime))),
            .. Of(x => x.MaybeMoment, ("null", null), ("min", Utc(0))),
            .. Of(x => x.Stamp, ("epoch", DateTimeOffset.UnixEpoch), ("min", DateTimeOffset.MinValue),
                ("max microsecond", new DateTimeOffset(DateTime.MaxValue.Ticks - 9, TimeSpan.Zero))),
            .. Of(x => x.Stamp, micro ? "SPO1018" : null, ("one tick", new DateTimeOffset(day.Ticks + 1, TimeSpan.Zero)),
                ("max", DateTimeOffset.MaxValue)),
            .. Of(x => x.Stamp, offsetRefusal, ("+14", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(14))),
                ("-14", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(-14))),
                ("+05:45", new DateTimeOffset(2026, 1, 1, 12, 0, 0, new TimeSpan(5, 45, 0))),
                ("-00:30", new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromMinutes(-30)))),
            .. Of(x => x.Day, ("min", DateOnly.MinValue), ("max", DateOnly.MaxValue), ("leap", new DateOnly(2028, 2, 29))),
            .. Of(x => x.Time, ("midnight", TimeOnly.MinValue), ("last microsecond", new TimeOnly(TimeOnly.MaxValue.Ticks - 9))),
            .. Of(x => x.Time, Db.TimestampResolutionTicks > 1 ? "SPO1037" : null, ("max", TimeOnly.MaxValue), ("one tick", new TimeOnly(1))),
            .. Of(x => x.Bytes, ("null", null), ("empty", []), ("one zero", [0]), ("zeros", [0, 0, 0]), ("zero inside", [1, 0, 2]),
                ("every byte", Enumerable.Range(0, 256).Select(i => (byte)i).ToArray())),
            .. Of(x => x.Color, ("zero", VrtColor.Zero), ("negative", VrtColor.Negative), ("largest", VrtColor.Largest)),
            .. Of(x => x.Color, text ? "SPO1019" : null, ("undefined", (VrtColor)42)),
            .. Of(x => x.Wide, ("smallest", VrtWide.Smallest), ("largest", VrtWide.Largest)),
            .. Of(x => x.Wide, text ? "SPO1019" : null, ("undefined", (VrtWide)9007199254740993L)),
            .. Of(x => x.Bits, ("none", VrtBits.None), ("one", VrtBits.C)),
            .. Of(x => x.Bits, text ? "SPO1019" : null, ("combined", VrtBits.A | VrtBits.C), ("undefined bits", (VrtBits)255)),
            .. Of(x => x.Spot, ("all null or zero", new VrtSpot(0, null, 0m)), ("empty label", new VrtSpot(-1.5, "", 99999999999999.9999m)),
                ("full", new VrtSpot(double.MaxValue, "\U0001F600 ", -0.0001m))),
            .. Of(x => x.Spot, "SPO1317", ("lone surrogate in a member", new VrtSpot(0, "a\ud800", 0m))),
            .. Of(x => x.Spot, "SPO1039", ("member too precise", new VrtSpot(0, null, 0.00001m))),
            .. Of(x => x.MaybeSpot, ("null", null), ("all null or zero", new VrtSpot(0, null, 0m)), ("empty label", new VrtSpot(0, "", 1m))),
        ];
        // SQLite stores no NaN, SQL Server no NaN and no infinity. SQLite keeps no negative zero, and SQL Server subnormals are not asserted.
        if (Sqlite || SqlServer)
            cases.AddRange(Of(x => x.Real, "SPO1262", ("NaN", double.NaN)));
        if (Sqlite || SqlServer)
            cases.AddRange(Of(x => x.MaybeReal, "SPO1262", ("NaN", double.NaN)));
        if (SqlServer)
            cases.AddRange(Of(x => x.Real, "SPO1262", ("+infinity", double.PositiveInfinity), ("-infinity", double.NegativeInfinity)));
        if (!SqlServer)
        {
            cases.AddRange(Of(x => x.Real, ("+infinity", double.PositiveInfinity), ("-infinity", double.NegativeInfinity),
                ("subnormal", double.Epsilon), ("-subnormal", -double.Epsilon)));
        }
        if (!SqlServer && !Sqlite)
            cases.AddRange(Of(x => x.Real, ("NaN", double.NaN)));
        // The sign of a zero is not kept: -0.0 equals 0.0, so it is no change over a zero.
        cases.AddRange(Of(x => x.Real, ("-0", -0.0)));
        return cases;
    }

    // ---- comparison ------------------------------------------------------------------------------------------------------------------

    private static bool Same(object? expected, object? actual) => (expected, actual) switch
    {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (double e, double a) => (e == 0 && a == 0) || BitConverter.DoubleToInt64Bits(e) == BitConverter.DoubleToInt64Bits(a),
        (DateTime e, DateTime a) => e.Ticks == a.Ticks && a.Kind == DateTimeKind.Utc,
        (DateTimeOffset e, DateTimeOffset a) => e.Ticks == a.Ticks && e.Offset == a.Offset,
        (string e, string a) => string.Equals(e, a, StringComparison.Ordinal),
        (byte[] e, byte[] a) => e.AsSpan().SequenceEqual(a),
        (VrtSpot e, VrtSpot a) => Same(e.X, a.X) && Same(e.Label, a.Label) && e.Amount == a.Amount,
        _ => expected.Equals(actual),
    };

    private static string Show(object? value) => value switch
    {
        null => "null",
        string s => s.Length > 40 ? $"string of {s.Length}" : "\"" + string.Concat(s.Select(c => c is >= ' ' and < '\u007f' ? c.ToString() : $"\\u{(int)c:x4}")) + "\"",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        DateTime t => $"{t:O} ({t.Kind})",
        DateTimeOffset o => o.ToString("O", CultureInfo.InvariantCulture),
        byte[] b => "bytes " + Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 16))) + $" ({b.Length})",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!,
    };

    private static void Check(List<string> failures, Case c, string way, object? actual)
    {
        // A decimal with a declared size reads back with that scale; an object in memory keeps the value it was given.
        if (!way.Contains("in memory", StringComparison.Ordinal) && c.Value is decimal && actual is decimal number && number.Scale != 6)
            failures.Add($"{c} [{way}]: scale {number.Scale}, declared 6");
        if (!Same(c.Value, actual))
            failures.Add($"{c} [{way}]: expected {Show(c.Value)}, got {Show(actual)}");
    }

    private static string CodeOf(Exception error) => error switch
    {
        SpoValueException value => value.Code,
        SpoQueryNotSupportedException query => query.Code,
        _ => error.GetType().Name + ": " + error.Message.Split('\n')[0],
    };

    private static string? Attempt(Action action)
    {
        try
        {
            action();
            return null;
        }
#pragma warning disable CA1031 // the failure is what the test reports
        catch (Exception ex)
        {
            return CodeOf(ex);
        }
#pragma warning restore CA1031
    }

    private static void ReadWay(List<string> failures, Case c, string way, Func<object?> read)
    {
        object? actual = null;
        if (Attempt(() => actual = read()) is { } error)
            failures.Add($"{c} [{way}]: {error}");
        else
            Check(failures, c, way, actual);
    }

    private static void NoFailures(List<string> failures) => Assert.True(failures.Count == 0, $"{failures.Count} values changed or were wrongly refused:\n" + string.Join('\n', failures));

    // ---- models ----------------------------------------------------------------------------------------------------------------------

    private SpoModelBuilder Builder(string formats)
    {
        var builder = new SpoModelBuilder().AddModule<ValueRoundTripModule>();
        if (formats == OtherFormats)
        {
            builder.UseStorageFormats(new SpoStorageFormats
            {
                Guid = SpoGuidFormat.TextLower,
                DateTime = SpoDateTimeFormat.TextUtc,
                DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
                Enum = SpoEnumFormat.TextPascalCase,
                Decimal = SpoDecimalFormat.ScaledInteger,
            });
        }
        return builder;
    }

    private SpoModel Model(string formats = Standard) => Builder(formats).Build(NewProvider());

    private static VrtItem NewItem(ISpoObjectSpace space) => space.CreateObject<VrtItem>();

    private Guid Seed(SpoModel model)
    {
        using var space = Open(model);
        var item = NewItem(space);
        space.CommitChanges();
        return item.Id;
    }

    private long Rows() => Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"VrtItem\""), CultureInfo.InvariantCulture);

    private VrtItem Load(SpoModel model, ISpoObjectSpace space, Guid id) => space.GetObjectByKey<VrtItem>(id)!;

    // ---- ways in ---------------------------------------------------------------------------------------------------------------------

    [ConformanceTheory]
    [InlineData(Standard)]
    [InlineData(OtherFormats)]
    public void AnInsertedValueComesBackByKeyListAndProjectionOrIsRefusedBeforeAnythingIsWritten(string formats)
    {
        var model = Model(formats);
        Seed(model);
        List<string> failures = [];
        foreach (var c in Cases(formats))
        {
            var before = Rows();
            var id = Guid.Empty;
            var refused = Attempt(() =>
            {
                using var space = Open(model);
                var item = NewItem(space);
                id = item.Id;
                c.Assign(item);
                space.CommitChanges();
            });
            if (refused is not null || c.Refusal is not null)
            {
                if (refused != c.Refusal)
                    failures.Add($"{c} [insert]: expected {c.Refusal ?? "success"}, got {refused ?? "success"}");
                else if (Rows() != before)
                    failures.Add($"{c} [insert]: refused but a row was written");
                continue;
            }

            ReadWay(failures, c, "by key", () =>
            {
                using var space = Open(model);
                return c.Read(Load(model, space, id));
            });
            ReadWay(failures, c, "list", () =>
            {
                using var space = Open(model);
                return c.Read(space.Query<VrtItem>().Where(x => x.Id == id).ToList().Single());
            });
            ReadWay(failures, c, "projection", () =>
            {
                using var space = Open(model);
                return c.Project(space, id);
            });
        }
        NoFailures(failures);
    }

    [ConformanceTheory]
    [InlineData(Standard)]
    [InlineData(OtherFormats)]
    public void AnUpdatedValueComesBackOrIsRefusedAndTheRowStays(string formats)
    {
        var model = Model(formats);
        List<string> failures = [];
        foreach (var c in Cases(formats))
        {
            var id = Seed(model);
            object? original;
            using (var space = Open(model))
                original = c.Read(Load(model, space, id));
            var changed = false;
            var refused = Attempt(() =>
            {
                using var space = Open(model);
                var item = Load(model, space, id);
                c.Assign(item);
                changed = space.IsModifiedObject(item);
                space.CommitChanges();
            });
            if (refused != c.Refusal)
            {
                failures.Add($"{c} [update]: expected {c.Refusal ?? "success"}, got {refused ?? "success"}");
                continue;
            }

            using var check = Open(model);
            var actual = c.Read(Load(model, check, id));
            if (refused is not null)
            {
                if (!Same(original, actual))
                    failures.Add($"{c} [update]: refused but the row changed to {Show(actual)}");
            }
            else
            {
                // A value equal to the stored one is no change; one that differs must be tracked, or it is silently lost.
                if (!changed && !Equals(original, c.Value) && !Same(original, c.Value))
                    failures.Add($"{c} [update]: not tracked as a change");
                Check(failures, c, "update", actual);
            }
        }
        NoFailures(failures);
    }

    [ConformanceFact]
    public void ANestedObjectSpaceHandsTheValueToItsParentAndTheDatabaseUnchanged()
    {
        var model = Model();
        List<string> failures = [];
        foreach (var c in Cases(Standard))
        {
            var id = Guid.Empty;
            object? inParent = null;
            var refused = Attempt(() =>
            {
                using var parent = Open(model);
                using var child = parent.CreateNestedObjectSpace();
                var item = child.CreateObject<VrtItem>();
                c.Assign(item);
                child.CommitChanges();
                id = item.Id;
                inParent = c.Read(parent.GetObjectByKey<VrtItem>(id)!);
                parent.CommitChanges();
            });
            if (refused != c.Refusal)
            {
                failures.Add($"{c} [nested]: expected {c.Refusal ?? "success"}, got {refused ?? "success"}");
                continue;
            }
            if (refused is not null)
                continue;
            Check(failures, c, "nested, parent copy in memory", inParent);
            using var check = Open(model);
            Check(failures, c, "nested", c.Read(Load(model, check, id)));
        }
        NoFailures(failures);
    }

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExecuteUpdateStoresTheValueUnchangedOrRefusesIt(bool constant)
    {
        var model = Model();
        var way = constant ? "ExecuteUpdate, constant" : "ExecuteUpdate, captured";
        List<string> failures = [];
        foreach (var c in Cases(Standard))
        {
            var id = Seed(model);
            object? original;
            using (var space = Open(model))
                original = c.Read(Load(model, space, id));
            var refused = Attempt(() =>
            {
                using var space = Open(model);
                Assert.Equal(1, c.Update(space, id, constant));
            });
            // A whole value type has no single column to set.
            if (c.Property.PropertyType == typeof(VrtSpot) || c.Property.PropertyType == typeof(VrtSpot?))
            {
                if (refused is null)
                {
                    using var whole = Open(model);
                    Check(failures, c, way, c.Read(Load(model, whole, id)));
                }
                else if (!refused.StartsWith("SPO1", StringComparison.Ordinal))
                    failures.Add($"{c} [{way}]: untyped refusal {refused}");
                continue;
            }

            using var check = Open(model);
            var actual = c.Read(Load(model, check, id));
            // A bulk statement refuses with the same code as a commit, or with the query refusal of its shape.
            if (refused is not null && (refused == c.Refusal || (c.Refusal is not null && refused == "SPO1013")))
            {
                if (!Same(original, actual))
                    failures.Add($"{c} [{way}]: refused but the row changed to {Show(actual)}");
            }
            else if (refused != c.Refusal)
                failures.Add($"{c} [{way}]: expected {c.Refusal ?? "success"}, got {refused ?? "success"}, stored {Show(actual)}");
            else
                Check(failures, c, way, actual);
        }
        NoFailures(failures);
    }

    [ConformanceFact]
    public void ManyRowsOfOneCommitAndTheirUpdateKeepEveryValue()
    {
        var model = Builder(Standard).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(model, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.BatchSize = 50));
        List<string> failures = [];
        var cases = Cases(Standard).Where(c => c.Refusal is null).ToList();
        var ids = new List<Guid>();
        using (var space = factory.CreateObjectSpace())
        {
            foreach (var c in cases)
            {
                var item = NewItem(space);
                c.Assign(item);
                ids.Add(item.Id);
            }
            space.CommitChanges();
        }
        Verify("batched insert", cases);

        // Every row takes the value of another case of the same property: one commit, many changed rows.
        var rotated = cases.GroupBy(c => c.Property.Name).SelectMany(g => g.Skip(1).Append(g.First())).ToList();
        using (var space = factory.CreateObjectSpace())
        {
            var items = space.Query<VrtItem>().ToList().ToDictionary(x => x.Id);
            for (var i = 0; i < rotated.Count; i++)
                rotated[i].Assign(items[ids[i]]);
            space.CommitChanges();
        }
        Verify("batched update", rotated);
        NoFailures(failures);

        void Verify(string way, List<Case> expected)
        {
            using var space = factory.CreateObjectSpace();
            var items = space.Query<VrtItem>().ToList().ToDictionary(x => x.Id);
            for (var i = 0; i < expected.Count; i++)
                Check(failures, expected[i], way, expected[i].Read(items[ids[i]]));
        }
    }

    [ConformanceFact]
    public void ARefusedRowOfAManyRowCommitLeavesNothingWritten()
    {
        var model = Model();
        Seed(model);
        using var space = Open(model);
        for (var i = 0; i < 10; i++)
            NewItem(space).Number = i;
        NewItem(space).Money = 0.0000001m;

        Assert.Equal("SPO1039", Attempt(() => space.CommitChanges()));
        Assert.Equal(1, Rows());
    }

    [ConformanceFact]
    public void FindOrCreateAndCloneKeepEveryValue()
    {
        var model = Model();
        List<string> failures = [];
        foreach (var c in Cases(Standard).Where(c => c.Refusal is null))
        {
            var id = Guid.Empty;
            var copyId = Guid.Empty;
            var error = Attempt(() =>
            {
                using (var space = Open(model))
                {
                    var key = Guid.CreateVersion7();
                    var item = space.FindOrCreate<VrtItem>(x => x.Id == key, c.Assign);
                    id = item.Id;
                    space.CommitChanges();
                }
                using (var space = Open(model))
                {
                    Check(failures, c, "FindOrCreate", c.Read(Load(model, space, id)));
                    var copy = space.Clone(Load(model, space, id));
                    Check(failures, c, "clone, in memory", c.Read(copy));
                    copyId = copy.Id;
                    space.CommitChanges();
                }
                using var check = Open(model);
                Check(failures, c, "clone", c.Read(Load(model, check, copyId)));
            });
            if (error is not null)
                failures.Add($"{c} [FindOrCreate and clone]: {error}");
        }
        NoFailures(failures);
    }

    // ---- ways out and change tracking ----------------------------------------------------------------------------------------------

    private List<(Case Case, Guid Id)> Stored(SpoModel model)
    {
        var cases = Cases(Standard).Where(c => c.Refusal is null).ToList();
        using var space = Open(model);
        var result = new List<(Case, Guid)>();
        foreach (var c in cases)
        {
            var item = NewItem(space);
            c.Assign(item);
            space.CreateObject<VrtHolder>().Item = item;
            result.Add((c, item.Id));
        }
        space.CommitChanges();
        return result;
    }

    [ConformanceFact]
    public void IncludeAndReloadGiveTheStoredValue()
    {
        var model = Model();
        var stored = Stored(model);
        List<string> failures = [];
        using (var space = Open(model))
        {
            var holders = space.Query<VrtHolder>().Include(h => h.Item).ToList().ToDictionary(h => h.Item!.Id, h => h.Item!);
            foreach (var (c, id) in stored)
                Check(failures, c, "include", c.Read(holders[id]));
        }

        using (var space = Open(model))
        {
            var items = space.Query<VrtItem>().ToList().ToDictionary(x => x.Id);
            foreach (var (c, id) in stored)
            {
                var item = items[id];
                space.ReloadObject(item);
                Check(failures, c, "reload", c.Read(item));
                Assert.False(space.IsModifiedObject(item), $"{c}: modified after reload");
            }
        }
        NoFailures(failures);
    }

    [ConformanceFact]
    public void AStreamGivesTheStoredValue()
    {
        var model = Model();
        var stored = Stored(model);
        List<string> failures = [];
        using var space = Open(model);
        var items = Frelis.SPO.Core.Query.SpoQueryableExtensions.AsEnumerable(space.Query<VrtItem>()).ToDictionary(x => x.Id);
        foreach (var (c, id) in stored)
            Check(failures, c, "stream", c.Read(items[id]));
        NoFailures(failures);
    }

    [ConformanceFact]
    public void AGroupKeyIsTheStoredValue()
    {
        var model = Model();
        var stored = Stored(model);
        List<string> failures = [];
        using var space = Open(model);
        foreach (var (c, id) in stored)
        {
            object? key = null;
            var refused = Attempt(() => key = c.GroupKey(space, id));
            if (refused is null)
                Check(failures, c, "group key", key);
            // A whole value type has no single column, and text decimals on SQLite cannot be grouped: both are query refusals.
            else if (refused != "SPO1013")
                failures.Add($"{c} [group key]: {refused}");
        }
        NoFailures(failures);
    }

    [ConformanceFact]
    public void ALoadedObjectIsNotModifiedAnEqualValueWritesNothingAndTheOriginalValueIsTheStoredOne()
    {
        var model = Model();
        var stored = Stored(model);
        List<string> failures = [];
        var versions = Db.Scalar("SELECT SUM(\"Version\") FROM \"VrtItem\"");
        using var space = Open(model);
        var items = space.Query<VrtItem>().ToList().ToDictionary(x => x.Id);
        foreach (var (c, id) in stored)
        {
            var item = items[id];
            // Assign the value again, as a new instance where the type has one.
            c.Assign(item);
            if (item.Bytes is { } bytes)
                item.Bytes = [.. bytes];
            item.Text = new string(item.Text.AsSpan());
            if (space.IsModifiedObject(item))
                failures.Add($"{c}: modified by an equal value");
            var original = space.GetOriginalValue(item, c.Property.Name);
            Check(failures, c, "original value", original);
        }
        Assert.False(space.IsModified);
        space.CommitChanges();
        Assert.Equal(versions, Db.Scalar("SELECT SUM(\"Version\") FROM \"VrtItem\""));
        NoFailures(failures);
    }

    // ---- the audit trail -------------------------------------------------------------------------------------------------------------

    [ConformanceFact]
    public async Task TheAuditTrailHoldsTextThatReadsBackAsTheValue()
    {
        var definition = Builder(Standard).UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString));
        await factory.ActivateAsync();
        var context = SpoExecutionContext.Create(b => b.UserId = "auditor");
        // The audit cases are the values that differ from their type's default.
        var cases = Cases(Standard).Where(c => c.Refusal is null && !IsDefault(c.Value) && c.Property.PropertyType != typeof(byte[])
            && c.Property.PropertyType != typeof(VrtSpot) && c.Property.PropertyType != typeof(VrtSpot?)).ToList();
        var ids = new List<Guid>();
        using (var space = factory.CreateObjectSpace(new SpoObjectSpaceOptions { Context = context }))
        {
            foreach (var c in cases)
            {
                var item = NewItem(space);
                c.Assign(item);
                ids.Add(item.Id);
            }
            await space.CommitChangesAsync();
        }

        var rows = Db.Rows($"SELECT a.\"entity_key\", v.\"field_name\", v.\"new_value\" FROM \"{AuditTables.ValueName}\" v JOIN \"{AuditTables.AuditName}\" a ON a.\"id\" = v.\"audit_id\"");
        var audit = rows.ToDictionary(r => (((string)r[0]!).ToUpperInvariant(), (string)r[1]!), r => r[2] as string);
        List<string> failures = [];
        for (var i = 0; i < cases.Count; i++)
        {
            var c = cases[i];
            if (!audit.TryGetValue((ids[i].ToString("D").ToUpperInvariant(), c.Property.Name), out var written))
            {
                failures.Add($"{c} [audit]: no value row");
                continue;
            }
            var type = Nullable.GetUnderlyingType(c.Property.PropertyType) ?? c.Property.PropertyType;
            object? parsed = written is null ? null : Parse(type, written);
            var expected = c.Value is DateTimeOffset moment ? moment.ToUniversalTime() : c.Value;
            if (!Same(expected, parsed))
                failures.Add($"{c} [audit]: text {Show(written)}");
        }
        NoFailures(failures);

        static object Parse(Type type, string text)
        {
            var invariant = CultureInfo.InvariantCulture;
            if (type.IsEnum)
                return Enum.Parse(type, text);
            if (type == typeof(bool))
                return bool.Parse(text);
            if (type == typeof(string))
                return text;
            if (type == typeof(Guid))
                return Guid.ParseExact(text, "D");
            if (type == typeof(double))
                return double.Parse(text, NumberStyles.Float, invariant);
            if (type == typeof(decimal))
                return decimal.Parse(text, NumberStyles.Number, invariant);
            if (type == typeof(DateTime))
                return DateTime.Parse(text, invariant, DateTimeStyles.RoundtripKind);
            if (type == typeof(DateTimeOffset))
                // The trail keeps the instant: AuditValueFormatter writes it as UTC.
                return DateTimeOffset.Parse(text, invariant, DateTimeStyles.RoundtripKind);
            if (type == typeof(int))
                return int.Parse(text, invariant);
            if (type == typeof(long))
                return long.Parse(text, invariant);
            if (type == typeof(DateOnly))
                return DateOnly.ParseExact(text, "O", invariant);
            return TimeOnly.ParseExact(text, "O", invariant);
        }
    }

    private static bool IsDefault(object? value) => value switch
    {
        null or "" or false or 0 or 0L or 0m or 0d => true,
        Guid id => id == Guid.Empty,
        DateTime time => time.Ticks == 0,
        DateTimeOffset stamp => stamp == default,
        DateOnly day => day == default,
        TimeOnly time => time == default,
        Enum member => Convert.ToInt64(member, CultureInfo.InvariantCulture) == 0,
        _ => false,
    };

    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSmallestSubnormalIsStoredExactlyOrRefusedWithItsRangeCode(bool negative)
    {
        using var model = Model();
        using var write = Open(model);
        var item = NewItem(write);
        var expected = negative ? -double.Epsilon : double.Epsilon;
        item.Real = expected;
        var failure = Record.Exception(() => write.CommitChanges());

        if (failure is null)
        {
            using var read = Open(model);
            var actual = Assert.IsType<VrtItem>(read.GetObjectByKey<VrtItem>(item.Id));
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual.Real));
            return;
        }

        Assert.True(SqlServer, $"Unexpected refusal on {model.Provider.Name}: {failure.GetType().Name}");
        Assert.Equal(SpoValueException.ProviderValueOutOfRangeCode, Assert.IsType<SpoValueException>(failure).Code);
        Assert.Equal(0L, Rows());
        Assert.Equal(SpoPendingIntent.Insert, write.GetPendingIntent(item));
        item.Real = negative ? -1d : 1d;
        Assert.Single(write.CommitChanges().Inserted);
        Assert.Equal(1L, Rows());
    }

    [ConformanceFact]
    public async Task EqualityUsesTheFullUnboundedTextWhenAParameterIsRebound()
    {
        using var model = Model();
        var prefix = new string('x', 4_000);
        var firstText = prefix + "a";
        var secondText = prefix + "b";
        Guid firstId, secondId;
        await using (var write = Open(model))
        {
            var first = NewItem(write);
            var second = NewItem(write);
            (first.Text, second.Text) = (firstText, secondText);
            await write.CommitChangesAsync();
            (firstId, secondId) = (first.Id, second.Id);
        }

        await using var read = Open(model);
        var value = firstText;
        var query = read.Query<VrtItem>().Where(item => item.Text == value).Select(item => item.Id);
        Assert.Equal(firstId, Assert.Single(await query.ToListAsync()));
        value = secondText;
        Assert.Equal(secondId, Assert.Single(await query.ToListAsync()));
        value = prefix;
        Assert.Empty(await query.ToListAsync());
    }

    // ---- decimals of other sizes ---------------------------------------------------------------------------------------------------

    [ConformanceFact]
    public void AWideDeclaredDecimalKeepsEveryDigitAndRefusesOneMore()
    {
        var model = new SpoModelBuilder().AddModule<ValueRoundTripWideModule>().Build(NewProvider());
        List<string> failures = [];
        foreach (var value in new[] { 0m, 0.0000000001m, -0.0000000001m, 999999999999999999.9999999999m, -999999999999999999.9999999999m })
        {
            var id = Guid.Empty;
            using (var space = Open(model))
            {
                var item = space.CreateObject<VrtWideDecimal>();
                item.Declared = value;
                id = item.Id;
                space.CommitChanges();
            }
            using var check = Open(model);
            var back = check.GetObjectByKey<VrtWideDecimal>(id)!.Declared;
            if (back != value || back.Scale != 10)
                failures.Add($"{value}: {back}");
        }
        foreach (var value in new[] { 0.00000000001m, 1_000_000_000_000_000_000m, decimal.MinValue })
        {
            using var space = Open(model);
            space.CreateObject<VrtWideDecimal>().Declared = value;
            if (Attempt(() => space.CommitChanges()) is var code && code != "SPO1039")
                failures.Add($"{value}: {code ?? "stored"}");
        }
        NoFailures(failures);
    }

    [ConformanceFact]
    public void ADecimalWithoutADeclaredSizeKeepsItsValueOrTheModelIsRefused()
    {
        var builder = new SpoModelBuilder().AddModule<ValueRoundTripFreeModule>();
        if (SqlServer)
        {
            // site/sql-server.md: "a model with a decimal that has no [SpoPrecision] is refused at activation (SPO1103)".
            var refused = Assert.ThrowsAny<Exception>(() => builder.Build(NewProvider()).OpenObjectSpace(Db).Dispose());
            Assert.Equal("SPO1103", (string?)refused.GetType().GetProperty("Code")?.GetValue(refused));
            return;
        }

        var model = builder.Build(NewProvider());
        List<string> failures = [];
        foreach (var value in new[] { 0m, 0.0000000000000000000000000001m, -0.0000000000000000000000000001m, decimal.MaxValue, decimal.MinValue,
            7.9228162514264337593543950335m, 1.100m })
        {
            var id = Guid.Empty;
            var refused = Attempt(() =>
            {
                using var space = Open(model);
                var item = space.CreateObject<VrtFreeDecimal>();
                item.Free = value;
                id = item.Id;
                space.CommitChanges();
            });
            if (refused is not null)
            {
                failures.Add($"{value}: {refused}");
                continue;
            }
            using var check = Open(model);
            var back = check.GetObjectByKey<VrtFreeDecimal>(id)!.Free;
            if (back != value)
                failures.Add($"{value}: {back}");
        }
        NoFailures(failures);
    }

    // ---- encrypted fields ------------------------------------------------------------------------------------------------------------

    private SpoModel SecretModel() => new SpoModelBuilder().AddModule<ValueRoundTripSecretModule>()
        .UseTenantKeys(new FixedRoot(), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10)).Build(NewProvider());

    [ConformanceFact]
    public void AProtectedValueComesBackExactlyOnEveryProvider()
    {
        var model = SecretModel();
        var context = SpoExecutionContext.Create(b => b.UserId = "alice");
        var samples = new (string? Text, double? Real, decimal? Money, DateTime? Moment, DateTimeOffset? Stamp, byte[]? Bytes)[]
        {
            (null, null, null, null, null, null),
            ("", -0.0, 0m, Utc(0), DateTimeOffset.MinValue, []),
            (" x ", double.NaN, decimal.MaxValue, Utc(DateTime.MaxValue.Ticks), DateTimeOffset.MaxValue, [0, 0]),
            ("a\0b", double.PositiveInfinity, decimal.MinValue, Utc(1), new DateTimeOffset(2026, 1, 1, 0, 0, 0, new TimeSpan(5, 45, 0)), [1, 0]),
            ("e\u0301\U0001F600", double.Epsilon, 1.100m, Utc(2), new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.FromHours(-14)), [255]),
        };
        List<string> failures = [];
        foreach (var sample in samples)
        {
            var id = Guid.Empty;
            using (var space = Db.OpenObjectSpace(model, context))
            {
                var item = space.CreateObject<VrtSecret>();
                (item.Text, item.Real, item.Money, item.Moment, item.Stamp, item.Bytes) = sample;
                id = item.Id;
                space.CommitChanges();
            }
            using var check = Db.OpenObjectSpace(model, context);
            var back = check.GetObjectByKey<VrtSecret>(id)!;
            foreach (var (name, expected, actual) in new (string, object?, object?)[]
            {
                ("Text", sample.Text, back.Text), ("Real", sample.Real, back.Real), ("Money", sample.Money, back.Money), ("Moment", sample.Moment, back.Moment),
                ("Stamp", sample.Stamp, back.Stamp), ("Bytes", sample.Bytes, back.Bytes),
            })
            {
                if (!Same(expected, actual))
                    failures.Add($"{name}: expected {Show(expected)}, got {Show(actual)}");
            }
            Assert.False(check.IsModifiedObject(back));
        }
        NoFailures(failures);
    }

    // ---- text that is not Unicode ----------------------------------------------------------------------------------------------------

    [ConformanceTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void AProtectedTextThatIsNotUnicodeIsRefused(int sample)
    {
        var model = SecretModel();
        var text = sample == 0 ? "a\ud800b" : "\udc00";
        using var space = Open(model);
        space.CreateObject<VrtSecret>().Text = text;
        Assert.Equal("SPO1317", Attempt(() => space.CommitChanges()));
    }

    [ConformanceFact]
    public void ATextAServerHookSetsIsCheckedToo()
    {
        var model = Model();
        using var space = Open(model);
        space.CreateObject<VrtHolder>().Note = "hook";
        Assert.Equal("SPO1317", Attempt(() => space.CommitChanges()));
        Assert.Equal(0L, Convert.ToInt64(Db.Scalar("SELECT COUNT(*) FROM \"VrtHolder\""), CultureInfo.InvariantCulture));
    }

    // One rule on every provider, local and remote: a text that is not Unicode is refused (SPO1317), never compared and never replaced.
    [ConformanceFact]
    public void ATextThatIsNotUnicodeIsRefusedInConditionsAndKeys()
    {
        var model = Model();
        using (var space = Open(model))
        {
            NewItem(space).Text = "a\ufffdb";
            space.CreateObject<VrtKeyed>("a\ufffdb");
            space.CommitChanges();
        }

        using var check = Open(model);
        var cut = "a\ud800b";
        string[] list = ["zz", cut];
        Refused(() => check.Query<VrtItem>().Count(x => x.Text == cut));
        Refused(() => check.Query<VrtItem>().Count(x => x.Text != cut));
        Refused(() => check.Query<VrtItem>().Count(x => x.Text.Contains(cut)));
        Refused(() => check.Query<VrtItem>().Count(x => x.Text.StartsWith(cut)));
        Refused(() => check.Query<VrtItem>().Count(x => list.Contains(x.Text)));
        Refused(() => check.GetObjectByKey<VrtKeyed>(cut));
        // Through a reference, the first query and one from the cached statement name the same column.
        foreach (var part in new[] { cut, "zz", cut })
        {
            if (part != cut)
                Assert.Equal(0, check.Query<VrtHolder>().Count(x => x.Item!.Text.Contains(part)));
            else if (Record.Exception(() => check.Query<VrtHolder>().Count(x => x.Item!.Text.Contains(part))) is SpoValueException named && !remote)
                Assert.Equal(nameof(VrtItem.Text), named.Column);
        }
        // A surrogate pair is text like any other, and the replacement character is found when it is asked for.
        Assert.Equal(0, check.Query<VrtItem>().Count(x => x.Text == "a\ud83d\ude00b"));
        Assert.Equal(1, check.Query<VrtItem>().Count(x => x.Text.Contains("\ufffd")));
        Assert.NotNull(check.GetObjectByKey<VrtKeyed>("a\ufffdb"));
        // A remote ObjectSpace has no bulk statements and no raw SQL (SPO1216).
        if (remote)
            return;
        Refused(() => check.Query<VrtItem>().Where(x => x.Text == cut).ExecuteUpdate(s => s.Set(x => x.Number, 1)));
        Refused(() => check.SqlQuery<int>($"SELECT COUNT(*) FROM {SpoSql.Table<VrtItem>()} WHERE {SpoSql.Identifier(nameof(VrtItem.Text))} = {cut}",
            new SpoSqlOptions { AcceptNotEnforcedReadOnly = true }).FirstOrDefault()); // SQL Server cannot enforce read-only
    }

    private static void Refused(Func<object?> run) => Assert.Equal(SpoValueException.TextNotUnicodeCode, Assert.Throws<SpoValueException>(() => run()).Code);
}
