using System.Linq.Expressions;
using System.Security.Cryptography;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Sql;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum EqState
{
    Minus = -1,
    Zero = 0,
    One = 1,
    Many = 1000,
}

[SpoEntity("2f0c8d6e-4b1a-4e7c-9a35-61d2b7e0c401")]
public partial class EqCustomer : SPOLiteObject<Guid>
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
}

/// <summary>The row of the equivalence suite (card P1.F10.6b): every field kind a filter compares, nullable where it can be, every enum format.</summary>
[SpoEntity("2f0c8d6e-4b1a-4e7c-9a35-61d2b7e0c402")]
public partial class EqRow : SPOLiteObject<Guid>
{
    [SpoField(1)] public int Tag { get => field; set => SetPropertyValue(nameof(Tag), ref field, value); }
    [SpoField(2)] public string Title { get => GetPropertyValue(nameof(Title), ref field); set => SetPropertyValue(nameof(Title), ref field, value); } = "";
    [SpoField(3)] public string? Note { get => field; set => SetPropertyValue(nameof(Note), ref field, value); }
    [SpoField(4)] public int Small { get => field; set => SetPropertyValue(nameof(Small), ref field, value); }
    [SpoField(5)] public long? Big { get => field; set => SetPropertyValue(nameof(Big), ref field, value); }
    [SpoField(6)] public double? Ratio { get => field; set => SetPropertyValue(nameof(Ratio), ref field, value); }
    [SpoField(7), SpoPrecision(18, 2)] public decimal? Amount { get => field; set => SetPropertyValue(nameof(Amount), ref field, value); }
    [SpoField(8)] public DateTime? Moment { get => field; set => SetPropertyValue(nameof(Moment), ref field, value); }
    [SpoField(9)] public DateTimeOffset? Instant { get => field; set => SetPropertyValue(nameof(Instant), ref field, value); }
    [SpoField(10)] public DateOnly? OnDay { get => field; set => SetPropertyValue(nameof(OnDay), ref field, value); }
    [SpoField(11)] public TimeOnly? AtTime { get => field; set => SetPropertyValue(nameof(AtTime), ref field, value); }
    [SpoField(12)] public Guid Code { get => field; set => SetPropertyValue(nameof(Code), ref field, value); }
    [SpoField(13)] public Guid? Branch { get => field; set => SetPropertyValue(nameof(Branch), ref field, value); }
    [SpoField(14)] public EqState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(15)] public EqState? MaybeState { get => field; set => SetPropertyValue(nameof(MaybeState), ref field, value); }
    [SpoField(16), SpoEnumFormat(SpoEnumFormat.TextCamelCase)] public EqState Camel { get => field; set => SetPropertyValue(nameof(Camel), ref field, value); }
    [SpoField(17), SpoEnumFormat(SpoEnumFormat.TextPascalCase)] public EqState? Pascal { get => field; set => SetPropertyValue(nameof(Pascal), ref field, value); }
    [SpoField(18)] public bool Flag { get => field; set => SetPropertyValue(nameof(Flag), ref field, value); }
    [SpoField(19)] public bool? MaybeFlag { get => field; set => SetPropertyValue(nameof(MaybeFlag), ref field, value); }
    [SpoField(20), SpoAssociation("EqRow-Customer")] public partial EqCustomer? Customer { get; set; }
    [SpoField(21)] public byte[]? Blob { get => field; set => SetPropertyValue(nameof(Blob), ref field, value); }
}

public sealed class SpoFilterEquivalenceModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [EqCustomer.SpoMetadata, EqRow.SpoMetadata];
}

/// <summary>
/// The equivalence suite of <see cref="SpoFilter"/> (card P1.F10.6b): each operator and combinator, and random trees over random rows,
/// select the same rows in SQL on the provider and in memory through <see cref="FilterEvaluator"/>, for current and original values.
/// </summary>
/// <remarks>The suite runs the rendered predicate as the restriction of a query root.</remarks>
public abstract class SpoFilterEquivalenceTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly bool remote = fixture.IsRemote;

    private static readonly Guid BranchA = new("0199d000-0000-7000-8000-0000000000a1");
    private static readonly Guid BranchB = new("0199d000-0000-7000-8000-0000000000b2");
    private static readonly Guid BranchC = new("0199d000-0000-7000-8000-0000000000c3");
    private static readonly Guid CustomerOne = new("0199d000-0000-7000-8000-0000000000f1");
    private static readonly Guid CustomerTwo = new("0199d000-0000-7000-8000-0000000000f2");
    private static readonly DateTime Noon = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    // The values of each field: nulls, empty strings, case and non-ASCII differences, boundary numbers, dates of each kind, every enum value.
    // Times are whole microseconds and stay off the ends of the range, which PostgreSQL and SQL Server store exactly.
    private static readonly string[] Titles =
        ["", "a", "A", "a ", "ab", "Ab", "é", "É", "中文", "\U0001F600", "x' OR '1'='1", "%_\\[", "ü\U0001F600z", "it's -- ; x"];
    private static readonly string?[] Notes = [null, "", "a", "A", "é", "\U0001F600", "it's -- ;", "a%"];
    private static readonly int[] Smalls = [int.MinValue, -1, 0, 1, 2, int.MaxValue];
    private static readonly long?[] Bigs = [null, long.MinValue, -1, 0, 1, long.MaxValue];
    private static readonly double?[] Ratios = [null, -1e308, -0.5, 0, 1.5, 1e308];
    private static readonly decimal?[] Amounts = [null, -9999999999999999.99m, -0.01m, 0m, 0.01m, 1.50m, 9999999999999999.99m];
    private static readonly DateTime?[] Moments =
    [
        null, new DateTime(1, 1, 2, 0, 0, 0, DateTimeKind.Utc), new DateTime(1969, 12, 31, 23, 59, 59, DateTimeKind.Utc).AddTicks(9_999_990),
        new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc), Noon, Noon.AddTicks(10), new DateTime(9999, 12, 30, 23, 59, 59, DateTimeKind.Utc),
    ];
    // Stored in UTC (the TextUtc format keeps no offset); a filter value with an offset compares by instant.
    private static readonly DateTimeOffset?[] Instants =
    [
        null, new DateTimeOffset(2026, 11, 18, 2, 0, 0, TimeSpan.FromHours(14)).ToUniversalTime(), new DateTimeOffset(2026, 11, 17, 0, 0, 0, TimeSpan.FromHours(-12)).AddDays(1).ToUniversalTime(),
        new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(Noon).AddTicks(10),
    ];
    private static readonly DateOnly?[] Days = [null, new DateOnly(1, 1, 2), new DateOnly(1970, 1, 1), new DateOnly(2026, 11, 17), new DateOnly(9999, 12, 30)];
    private static readonly TimeOnly?[] Times = [null, TimeOnly.MinValue, new TimeOnly(12, 0).Add(TimeSpan.FromTicks(10)), new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9_999_990))];
    private static readonly Guid[] Codes = [Guid.Empty, BranchA, BranchB, new("ffffffff-ffff-ffff-ffff-ffffffffffff")];
    private static readonly Guid?[] Branches = [null, BranchA, BranchB, BranchC];
    private static readonly EqState[] States = [EqState.Minus, EqState.Zero, EqState.One, EqState.Many];
    private static readonly EqState?[] MaybeStates = [null, EqState.Minus, EqState.Zero, EqState.One, EqState.Many];
    private static readonly bool?[] Flags = [null, true, false];
    private static readonly Guid?[] Customers = [null, CustomerOne, CustomerTwo];

    // Bytes: null, empty, short arrays that differ in length only, a 32-byte hash and a hash that differs in its last byte (card P1.F10.14).
    private static readonly byte[] Hash = SHA256.HashData("alpha"u8);
    private static readonly byte[] NearHash = [.. Hash[..^1], (byte)(Hash[^1] ^ 1)];
    private static readonly byte[]?[] Blobs = [null, [], [0], [0, 0], Hash, NearHash, [0xFF, 0xFF], [.. Hash, 0]];

    private SpoModel Model() => new SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>()
        .UseStorageFormats(new SpoStorageFormats { Decimal = SpoDecimalFormat.ScaledInteger, DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc })
        .Build(NewProvider());

    /// <summary>Gives a row the values number <paramref name="i"/> of each list: every value of every list is in the table of 14 rows.</summary>
    private static void Fill(EqRow row, int i, IReadOnlyDictionary<Guid, EqCustomer> customers)
    {
        row.Title = Titles[i % Titles.Length];
        row.Note = Notes[i % Notes.Length];
        row.Small = Smalls[i % Smalls.Length];
        row.Big = Bigs[i % Bigs.Length];
        row.Ratio = Ratios[i % Ratios.Length];
        row.Amount = Amounts[i % Amounts.Length];
        row.Moment = Moments[i % Moments.Length];
        row.Instant = Instants[i % Instants.Length];
        row.OnDay = Days[i % Days.Length];
        row.AtTime = Times[i % Times.Length];
        row.Code = Codes[i % Codes.Length];
        row.Branch = Branches[i % Branches.Length];
        row.State = States[i % States.Length];
        row.MaybeState = MaybeStates[i % MaybeStates.Length];
        row.Camel = States[(i + 1) % States.Length];
        row.Pascal = MaybeStates[(i + 2) % MaybeStates.Length];
        row.Flag = i % 2 == 0;
        row.MaybeFlag = Flags[i % Flags.Length];
        row.Customer = Customers[i % Customers.Length] is { } key ? customers[key] : null;
        row.Blob = Blobs[i % Blobs.Length];
    }

    /// <summary>Random values from the same lists, so equalities hit.</summary>
    private static void Fill(EqRow row, Random random, IReadOnlyDictionary<Guid, EqCustomer> customers)
    {
        T Pick<T>(T[] values) => values[random.Next(values.Length)];
        row.Title = Pick(Titles);
        row.Note = Pick(Notes);
        row.Small = Pick(Smalls);
        row.Big = Pick(Bigs);
        row.Ratio = Pick(Ratios);
        row.Amount = Pick(Amounts);
        row.Moment = Pick(Moments);
        row.Instant = Pick(Instants);
        row.OnDay = Pick(Days);
        row.AtTime = Pick(Times);
        row.Code = Pick(Codes);
        row.Branch = Pick(Branches);
        row.State = Pick(States);
        row.MaybeState = Pick(MaybeStates);
        row.Camel = Pick(States);
        row.Pascal = Pick(MaybeStates);
        row.Flag = random.Next(2) == 0;
        row.MaybeFlag = Pick(Flags);
        row.Customer = Pick(Customers) is { } key ? customers[key] : null;
        row.Blob = Pick(Blobs);
    }

    private List<EqRow> Seed(SpoModel model, int count, Action<EqRow, int, IReadOnlyDictionary<Guid, EqCustomer>> fill)
    {
        using var space = Open(model);
        var customers = new Dictionary<Guid, EqCustomer>();
        foreach (var key in (Guid[])[CustomerOne, CustomerTwo])
        {
            var customer = space.CreateObject<EqCustomer>(key);
            customer.Name = "c";
            customers.Add(key, customer);
        }
        var rows = new List<EqRow>();
        for (var i = 0; i < count; i++)
        {
            var row = space.CreateObject<EqRow>();
            row.Tag = i;
            fill(row, i, customers);
            rows.Add(row);
        }
        space.CommitChanges();
        return rows;
    }

    private static ISpoExecutionContext FullContext() => SpoExecutionContext.Create(b =>
    {
        b.UserId = "a";
        b.TenantId = BranchA;
        b.CurrentCompanyId = BranchB;
        b.ActiveCompanyIds.Add(BranchC);
        b.Roles.Add("a");
        b.Roles.Add("é");
        b.Roles.Add("Admin");
        b.SetItem("small", 1);
        b.SetItem("big", 0L);
        b.SetItem("ratio", -0.5);
        b.SetItem("amount", 0.01m);
        b.SetItem("moment", Noon.ToLocalTime());
        b.SetItem("instant", new DateTimeOffset(2026, 11, 17, 14, 0, 0, TimeSpan.FromHours(2)));
        b.SetItem("day", new DateOnly(2026, 11, 17));
        b.SetItem("time", new TimeOnly(12, 0));
        b.SetItem("state", EqState.One);
        b.SetItem("flag", true);
        b.SetItem("code", BranchB);
        b.SetItem("title", "A");
        b.SetItem("hash", Hash);
    });

    private static readonly ISpoExecutionContext EmptyContext = SpoExecutionContext.Create(_ => { });

    private sealed class Runner(SpoFilterEquivalenceTests suite, SpoModel model, ISpoObjectSpace space)
    {
        private readonly EntityInfo info = model.FindEntity(typeof(EqRow))!; // Safe: the module registers EqRow.

        public List<int> Sql(SpoFilter filter, ISpoExecutionContext? context)
        {
            using var connection = suite.OpenConnection();
            var dialect = ((ISqlDialectProvider)connection).Dialect;
            var predicate = FilterRenderer.Render(filter, info, context, dialect, model.Provider.Name);
            return [.. new SpoQueryable<EqRow>((SpoObjectSpace)space, typeof(EqRow), predicate).AsEnumerable().Select(r => r.Tag).Order()];
        }

        public static List<int> Memory(SpoFilter filter, EntityInfo info, IEnumerable<EqRow> rows, ISpoExecutionContext? context, bool original = false)
        {
            var evaluator = FilterEvaluator.Create(filter, info);
            return [.. rows.Where(r => evaluator.Matches(r, context, original)).Select(r => r.Tag).Order()];
        }

        public List<EqRow> All() => [.. new SpoQueryable<EqRow>((SpoObjectSpace)space, typeof(EqRow)).AsEnumerable()];

        public EntityInfo Info => info;
    }

    // Each filter in SQL, over the rows as created (the objects a commit holds) and as loaded, under each context.
    private void SqlEqualsMemory(params Expression<Func<EqRow, bool>>[] lambdas)
    {
        var model = Model();
        var created = Seed(model, 14, Fill);
        using var space = Open(model);
        var runner = new Runner(this, model, space);
        var loaded = runner.All();
        Assert.Equal(14, loaded.Count);
        foreach (var lambda in lambdas)
        {
            var filter = SpoFilter.FromLambda(lambda);
            foreach (var context in (ISpoExecutionContext?[])[FullContext(), EmptyContext, null])
            {
                var sql = runner.Sql(filter, context);
                Assert.True(sql.SequenceEqual(Runner.Memory(filter, runner.Info, created, context)), $"{lambda} (created) on {model.Provider.Name}");
                Assert.True(sql.SequenceEqual(Runner.Memory(filter, runner.Info, loaded, context)), $"{lambda} (loaded) on {model.Provider.Name}");
            }
        }
    }

    [ConformanceFact]
    public void PromotedLongAndSavedFilterComparisonsHaveExactNumericSemantics()
    {
        var model = Model();
        long?[] values = [null, long.MinValue, -1, 0, 2, 3, 4, 5, 9_007_199_254_740_992L, 9_007_199_254_740_993L, long.MaxValue];
        var created = Seed(model, values.Length, (row, index, customers) =>
        {
            Fill(row, index, customers);
            row.Big = values[index];
            row.Small = index - 1;
        });
        using var space = Open(model);
        var runner = new Runner(this, model, space);
        foreach (var value in new[] { 2.5m, 3.5m, -0.5m, 9_223_372_036_854_775_808m, -9_223_372_036_854_775_809m })
        {
            Expression<Func<EqRow, bool>>[] predicates =
            [
                x => x.Big == value, x => x.Big != value, x => x.Big < value, x => x.Big <= value, x => x.Big > value, x => x.Big >= value,
                x => value == x.Big, x => value != x.Big, x => value < x.Big, x => value <= x.Big, x => value > x.Big, x => value >= x.Big,
            ];
            foreach (var predicate in predicates)
            {
                var expected = created.Where(predicate.Compile()).Select(r => r.Tag).Order().ToArray();
                Assert.Equal(expected, space.Query<EqRow>().Where(predicate).ToList().Select(r => r.Tag).Order());
                var filter = SpoFilter.FromLambda(predicate);
                Assert.Equal(expected, space.Query<EqRow>().Where(filter).ToList().Select(r => r.Tag).Order());
                Assert.Equal(expected, Runner.Memory(filter, runner.Info, created, null));
            }
        }
        foreach (var value in new[] { 2.5, 3.5, -0.5, 9_007_199_254_740_991.0, 2e19, -2e19, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Expression<Func<EqRow, bool>>[] predicates =
            [
                x => x.Big == value, x => x.Big != value, x => x.Big < value, x => x.Big <= value, x => x.Big > value, x => x.Big >= value,
                x => value == x.Big, x => value != x.Big, x => value < x.Big, x => value <= x.Big, x => value > x.Big, x => value >= x.Big,
            ];
            foreach (var predicate in predicates)
            {
                var expected = created.Where(predicate.Compile()).Select(r => r.Tag).Order().ToArray();
                Assert.Equal(expected, space.Query<EqRow>().Where(predicate).ToList().Select(r => r.Tag).Order());
                var filter = SpoFilter.FromLambda(predicate);
                Assert.Equal(expected, space.Query<EqRow>().Where(filter).ToList().Select(r => r.Tag).Order());
                Assert.Equal(expected, Runner.Memory(filter, runner.Info, created, null));
            }
        }
        decimal?[] members = [null, 2m, 3.5m, 9_223_372_036_854_775_808m];
        Expression<Func<EqRow, bool>> membership = row => members.Contains(row.Big);
        var expectedMembers = created.Where(membership.Compile()).Select(row => row.Tag).Order().ToArray();
        Assert.Equal(expectedMembers, space.Query<EqRow>().Where(membership).ToList().Select(row => row.Tag).Order());
        var memberFilter = SpoFilter.FromLambda(membership);
        Assert.Equal(expectedMembers, space.Query<EqRow>().Where(memberFilter).ToList().Select(row => row.Tag).Order());
        Assert.Equal(expectedMembers, Runner.Memory(memberFilter, runner.Info, created, null));
        var memberText = SpoFilter.Parse<EqRow>("Big in (null, 2, 3.5, 9223372036854775808)");
        Assert.Equal(expectedMembers, space.Query<EqRow>().Where(memberText).ToList().Select(row => row.Tag).Order());
        Assert.Equal(expectedMembers, Runner.Memory(memberText, runner.Info, created, null));
        var textFilter = SpoFilter.Parse<EqRow>("Small gt 3.5");
        var expectedText = created.Where(row => row.Small > 3.5).Select(row => row.Tag).Order().ToArray();
        Assert.Equal(expectedText, space.Query<EqRow>().Where(textFilter).ToList().Select(row => row.Tag).Order());
        Assert.Equal(expectedText, Runner.Memory(textFilter, runner.Info, created, null));
        var saved = SpoFilter.FromJson<EqRow>(textFilter.ToJson());
        Assert.Equal(expectedText, space.Query<EqRow>().Where(saved).ToList().Select(row => row.Tag).Order());
        Assert.Equal(expectedText, Runner.Memory(saved, runner.Info, created, null));
        Expression<Func<EqRow, bool>> roundedDouble = row => row.Big == 9_007_199_254_740_992.0;
        var queryError = Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(roundedDouble).ToList());
        var filterError = Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda(roundedDouble));
        Assert.Equal("SPO1013", queryError.Code);
        Assert.Equal(queryError.Code, filterError.Code);
        Assert.Contains(nameof(EqRow.Big), filterError.Message, StringComparison.Ordinal);
    }

    [ConformanceFact]
    public void EachComparisonOfEachFieldKindAgrees()
    {
        var day = new DateOnly(1970, 1, 1);
        var time = new TimeOnly(12, 0);
        var instant = new DateTimeOffset(2026, 11, 17, 14, 0, 0, TimeSpan.FromHours(2));
        var local = Noon.ToLocalTime();
        SqlEqualsMemory(
            x => x.Title == "a", x => x.Title != "a", x => x.Title == "", x => x.Title == "a ", x => x.Title == "é", x => x.Title == "\U0001F600",
            x => x.Note == null, x => x.Note != null, x => x.Note == "", x => x.Note != "", x => x.Note == "A",
            x => x.Small == int.MinValue, x => x.Small != 0, x => x.Small < 0, x => x.Small <= -1, x => x.Small > 1, x => x.Small >= int.MaxValue,
            x => x.Big == null, x => x.Big != null, x => x.Big == long.MinValue, x => x.Big != 0, x => x.Big < 0, x => x.Big <= long.MinValue,
            x => x.Big > 0, x => x.Big >= long.MaxValue, x => x.Big.HasValue,
            x => x.Ratio == null, x => x.Ratio == 0, x => x.Ratio != 1.5, x => x.Ratio < 0, x => x.Ratio <= -1e308, x => x.Ratio > 1, x => x.Ratio >= 1e308,
            x => x.Amount == null, x => x.Amount == 0.01m, x => x.Amount == 1.5m, x => x.Amount != 0, x => x.Amount < 0, x => x.Amount <= -0.01m,
            x => x.Amount > 1.49m, x => x.Amount >= 9999999999999999.99m,
            x => x.Moment == null, x => x.Moment == Noon, x => x.Moment != Noon, x => x.Moment < Noon, x => x.Moment <= Noon, x => x.Moment > Noon,
            x => x.Moment >= Noon, x => x.Moment == local, x => x.Moment > new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            x => x.Instant == null, x => x.Instant == instant, x => x.Instant != instant, x => x.Instant < instant, x => x.Instant >= instant,
            x => x.OnDay == null, x => x.OnDay == day, x => x.OnDay != day, x => x.OnDay < day, x => x.OnDay >= day,
            x => x.AtTime == null, x => x.AtTime == time, x => x.AtTime > time, x => x.AtTime <= time,
            x => x.Code == Guid.Empty, x => x.Code != BranchA, x => x.Branch == null, x => x.Branch == BranchA, x => x.Branch != BranchA,
            x => x.State == EqState.Minus, x => x.State != EqState.Zero, x => x.State < EqState.Zero, x => x.State >= EqState.One,
            x => x.MaybeState == null, x => x.MaybeState == EqState.Many, x => x.MaybeState != EqState.Many, x => x.MaybeState > EqState.Minus,
            x => x.MaybeState <= EqState.Zero,
            x => x.Camel == EqState.Minus, x => x.Camel != EqState.Many, x => x.Pascal == null, x => x.Pascal == EqState.One, x => x.Pascal != EqState.One,
            x => x.Flag, x => !x.Flag, x => x.Flag == false, x => x.MaybeFlag == null, x => x.MaybeFlag == true, x => x.MaybeFlag != true,
            x => x.MaybeFlag == false,
            x => x.Customer == null, x => x.Customer != null, x => x.Customer!.Id == CustomerOne, x => x.Customer!.Id != CustomerOne);
    }

    [ConformanceFact]
    public void BytesAgreeOnEqualityEmptyAndNull()
    {
        var hash = Hash;
        var near = NearHash;
        var empty = Array.Empty<byte>();
        byte[]? none = null;
        SqlEqualsMemory(
            x => x.Blob == hash, x => x.Blob != hash, x => x.Blob == near, x => x.Blob != near, x => x.Blob == empty, x => x.Blob != empty,
            x => x.Blob == new byte[] { 0 }, x => x.Blob == new byte[] { 0, 0 }, x => x.Blob == new byte[] { 0xFF, 0xFF }, x => x.Blob == none, x => x.Blob != none,
            x => x.Blob == null, x => x.Blob != null, x => hash == x.Blob, x => !(x.Blob == hash), x => x.Blob == hash || x.Blob == near,
            x => x.Blob != hash && x.Blob != null, x => x.Blob == SpoFilterContext.Item<byte[]>("hash"), x => x.Blob != SpoFilterContext.Item<byte[]>("hash"),
            x => x.Blob == SpoFilterContext.Item<byte[]>("missing"));
    }

    [ConformanceFact]
    public void ALookupByAHashFindsExactlyItsRowAndNotEqualKeepsNullRows()
    {
        var model = Model();
        Seed(model, 16, Fill);
        using var space = Open(model);
        var runner = new Runner(this, model, space);
        var loaded = runner.All();
        // Two rows hold each value of the list (16 rows, 8 values), so the lookup finds exactly those two, and not the near hash.
        var found = runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob == Hash), null);
        Assert.Equal([4, 12], found);
        Assert.Equal([5, 13], runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob == NearHash), null));
        Assert.Equal([1, 9], runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob == Array.Empty<byte>()), null));
        Assert.Equal([0, 8], runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob == null), null));
        // SQL Server ignores trailing 0x00 in varbinary equality; the rows 7 and 15 differ from the hash only by one, rows 2 and 3 by length only.
        var padded = Blobs[7]!;
        Assert.Equal([7, 15], runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob == padded), null));
        Assert.Equal([2, 10], runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob == new byte[] { 0 }), null));
        Assert.Equal([3, 11], runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob == new byte[] { 0, 0 }), null));
        Assert.Equal(Enumerable.Range(0, 16).Except([7, 15]), runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob != padded), null));
        // D-46: != includes the null rows, as C# does.
        Assert.Equal(Enumerable.Range(0, 16).Except([4, 12]), runner.Sql(SpoFilter.FromLambda<EqRow>(x => x.Blob != Hash), null));
        Assert.Equal(found, Runner.Memory(SpoFilter.FromLambda<EqRow>(x => x.Blob == Hash), runner.Info, loaded, null));
    }

    [ConformanceFact]
    public void OrderingAndSetsOnBytesStayTheTypedError()
    {
        var hashes = new[] { Hash };
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda<EqRow>(x => hashes.Contains(x.Blob!))).Code);
        // A comparison other than equality cannot be written in a lambda over byte[], so it comes from a hand-built filter: refused when rendered and in memory.
        var model = Model();
        var info = model.FindEntity(typeof(EqRow))!;
        var ordered = new SpoFilter(typeof(EqRow), new SpoFilterComparison("Blob", SpoComparisonOperator.LessThan, new SpoFilterLiteral(Hash)));
        using var connection = OpenConnection();
        var dialect = ((ISqlDialectProvider)connection).Dialect;
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => FilterRenderer.Render(ordered, info, null, dialect, model.Provider.Name)).Code);
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => FilterEvaluator.Create(ordered, info)).Code);
    }

    [ConformanceFact]
    public void StringMatchesAgreeAndANullFieldMatchesNothing() => SqlEqualsMemory(
        x => x.Title.StartsWith("a", StringComparison.Ordinal), x => x.Title.StartsWith("A", StringComparison.Ordinal),
        x => x.Title.StartsWith("", StringComparison.Ordinal), x => x.Title.EndsWith(" ", StringComparison.Ordinal),
        x => x.Title.EndsWith("\U0001F600z", StringComparison.Ordinal), x => x.Title.Contains("\U0001F600"), x => x.Title.Contains("%"),
        x => x.Title.Contains("_"), x => x.Title.Contains("["), x => x.Title.Contains("\\"), x => x.Title.Contains("'"), x => x.Title.Contains("é"),
        x => x.Title.Contains("中"), x => x.Title.Contains(""), x => x.Note!.StartsWith("a", StringComparison.Ordinal), x => x.Note!.Contains(""),
        x => x.Note!.EndsWith("%", StringComparison.Ordinal), x => !x.Note!.Contains("a"));

    [ConformanceFact]
    public void CombinatorsAndSetsAgree()
    {
        Guid[] codes = [BranchA, Guid.Empty];
        List<Guid?> branches = [BranchB, null];
        string[] titles = ["a", "A", "a ", "中文", "nope"];
        List<string?> notes = ["", null];
        int[] smalls = [int.MinValue, 2];
        long[] bigs = [long.MaxValue, -1];
        int[] none = [];
        SqlEqualsMemory(
            x => x.Small > 0 && x.Flag, x => x.Small > 0 || x.Note == null, x => !(x.Small > 0 && x.Flag), x => !(x.Big < 0 || x.Ratio > 0),
            x => (x.Moment > Noon || x.Amount < 0) && !(x.MaybeFlag == true), x => x.Big != null && (x.Big > 0 || x.Big < -0),
            x => codes.Contains(x.Code), x => !codes.Contains(x.Code), x => branches.Contains(x.Branch), x => !branches.Contains(x.Branch),
            x => titles.Contains(x.Title), x => !titles.Contains(x.Title), x => notes.Contains(x.Note), x => !notes.Contains(x.Note),
            x => smalls.Contains(x.Small), x => x.Big.HasValue && bigs.Contains(x.Big.Value), x => !(x.Big.HasValue && bigs.Contains(x.Big.Value)),
            x => none.Contains(x.Small), x => !none.Contains(x.Small), x => true, x => false, x => !(x.Small > 0) || false);
    }

    // #557: a saved filter takes a list of every type a single comparison takes, and selects what the query and LINQ to Objects select.
    [ConformanceFact]
    public void ListsOfEveryTypeSelectTheRowsOfTheQueryInEveryForm()
    {
        var model = Model();
        var created = Seed(model, 14, Fill);
        using var space = Open(model);
        var evaluated = space.Query<EqRow>().ToList();
        var info = model.FindEntity(typeof(EqRow))!; // Safe: the module registers EqRow.

        bool[] flags = [false];
        List<bool?> maybeFlags = [null, false];
        decimal?[] amounts = [null, 1.5000m, -0.01m];
        double?[] ratios = [null, -0.0, 1.5];
        DateOnly?[] days = [null, new DateOnly(1970, 1, 1), new DateOnly(9999, 12, 30)];
        TimeOnly?[] times = [TimeOnly.MinValue, new TimeOnly(12, 0).Add(TimeSpan.FromTicks(10))];
        DateTime?[] moments = [null, Noon, Noon.AddTicks(10)];
        DateTimeOffset?[] instants = [Instants[1]!.Value.ToOffset(TimeSpan.FromHours(-7)), Instants[3]!.Value.ToOffset(TimeSpan.FromHours(5))];
        EqState[] states = [EqState.Minus, EqState.Many];
        List<EqState?> maybeStates = [null, EqState.Zero];
        EqState[] camel = [EqState.Minus, EqState.One];
        List<EqState?> pascal = [null, EqState.Many];

        (Expression<Func<EqRow, bool>> Lambda, string Text, object?[] Arguments)[] cases =
        [
            (x => flags.Contains(x.Flag), "Flag in (false)", []),
            (x => !maybeFlags.Contains(x.MaybeFlag), "not MaybeFlag in (null, false)", []),
            (x => amounts.Contains(x.Amount), "Amount in (null, 1.50, -0.01)", []),
            (x => ratios.Contains(x.Ratio), "Ratio in (null, 0, 1.5)", []),
            (x => !days.Contains(x.OnDay), "not OnDay in (null, '1970-01-01', '9999-12-30')", []),
            (x => times.Contains(x.AtTime), "AtTime in ('00:00', '12:00:00.000001')", []),
            (x => moments.Contains(x.Moment), "Moment in (null, '2026-11-17T12:00:00Z', '2026-11-17T12:00:00.000001Z')", []),
            (x => instants.Contains(x.Instant), "Instant in (?, ?)", [instants[0], instants[1]]),
            (x => states.Contains(x.State), "State in ('Minus', ?)", [EqState.Many]),
            (x => !maybeStates.Contains(x.MaybeState), "not MaybeState in (null, 'Zero')", []),
            (x => camel.Contains(x.Camel), "Camel in ('Minus', 'One')", []),
            (x => pascal.Contains(x.Pascal), "Pascal in (null, 'Many')", []),
        ];
        var evaluator = (SpoFilter filter) => Runner.Memory(filter, info, evaluated, null);
        foreach (var (lambda, text, arguments) in cases)
        {
            var expected = created.Where(lambda.Compile()).Select(r => r.Tag).Order().ToArray();
            var queried = space.Query<EqRow>().Where(lambda).ToList().Select(r => r.Tag).Order().ToArray();
            Assert.True(expected.SequenceEqual(queried), $"{lambda} (query) on {model.Provider.Name}: expected {string.Join(",", expected)}, got {string.Join(",", queried)}");
            var filter = SpoFilter.FromLambda(lambda);
            foreach (var form in (SpoFilter[])[filter, SpoFilter.Parse<EqRow>(text, arguments), SpoFilter.FromJson<EqRow>(filter.ToJson())])
            {
                var selected = space.Query<EqRow>().Where(form).ToList().Select(r => r.Tag).Order().ToArray();
                Assert.True(expected.SequenceEqual(selected), $"{lambda} on {model.Provider.Name}: expected {string.Join(",", expected)}, got {string.Join(",", selected)}");
                Assert.True(expected.SequenceEqual(evaluator(form)), $"{lambda} in memory on {model.Provider.Name}");
            }
        }
    }

    // An empty list is FALSE and a list of null only is the null check, in the query and in the filter.
    [ConformanceFact]
    public void EmptyAndNullOnlyListsSelectTheRowsOfTheQuery()
    {
        var model = Model();
        var created = Seed(model, 14, Fill);
        using var space = Open(model);
        var loaded = space.Query<EqRow>().ToList();
        var info = model.FindEntity(typeof(EqRow))!; // Safe: the module registers EqRow.
        List<EqState?> onlyNull = [null];
        DateOnly?[] noDays = [];
        bool?[] noFlags = [];
        int[] noNumbers = [];
        Expression<Func<EqRow, bool>>[] lambdas =
        [
            x => onlyNull.Contains(x.MaybeState), x => !onlyNull.Contains(x.MaybeState), x => noDays.Contains(x.OnDay), x => !noDays.Contains(x.OnDay),
            x => noFlags.Contains(x.MaybeFlag), x => noNumbers.Contains(x.Small), x => !noNumbers.Contains(x.Small),
        ];
        foreach (var lambda in lambdas)
        {
            var expected = created.Where(lambda.Compile()).Select(r => r.Tag).Order().ToArray();
            Assert.Equal(expected, space.Query<EqRow>().Where(lambda).ToList().Select(r => r.Tag).Order());
            var filter = SpoFilter.FromLambda(lambda);
            Assert.Equal(expected, space.Query<EqRow>().Where(filter).ToList().Select(r => r.Tag).Order());
            Assert.Equal(expected, Runner.Memory(filter, info, loaded, null));
            // The saved form reads back as the same filter and selects the same rows.
            var saved = SpoFilter.FromJson<EqRow>(filter.ToJson());
            Assert.Equal(filter, saved);
            Assert.Equal(expected, space.Query<EqRow>().Where(saved).ToList().Select(r => r.Tag).Order());
        }
    }

    // A database that cannot hold NaN refuses it in a list as in a single comparison; no database compares it as C# does, so
    // the in-memory predicate refuses it too, and it has no JSON form.
    [ConformanceFact]
    public void ANaNInAListIsRefusedAsInASingleComparison()
    {
        var model = Model();
        Seed(model, 14, Fill);
        using var space = Open(model);
        var loaded = space.Query<EqRow>().ToList();
        var info = model.FindEntity(typeof(EqRow))!; // Safe: the module registers EqRow.
        var nan = double.NaN;
        double?[] list = [nan, 2.5];
        Expression<Func<EqRow, bool>>[] lambdas = [x => x.Ratio == nan, x => x.Ratio > nan, x => list.Contains(x.Ratio), x => !list.Contains(x.Ratio)];
        (SpoFilter Filter, Expression<Func<EqRow, bool>> Lambda)[] filters =
        [
            .. lambdas.Select(lambda => (SpoFilter.FromLambda(lambda), lambda)),
            (SpoFilter.Parse<EqRow>("Ratio in (?, 2.5)", [nan]), lambdas[2]),
        ];
        foreach (var (filter, lambda) in filters)
        {
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => Runner.Memory(filter, info, loaded, null)).Code);
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => filter.ToJson()).Code);
            int[] Read(Func<IQueryable<EqRow>, IQueryable<EqRow>> where) => [.. where(space.Query<EqRow>()).ToList().Select(x => x.Tag).Order()];
            if (model.Provider.Name == "PostgreSQL" && !remote)
                Assert.Equal(Read(q => q.Where(lambda)), Read(q => q.Where(filter))); // the database holds NaN: the saved filter runs as the query does
            else
                Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<EqRow>().Where(filter).ToList()).Code);
        }
    }

    // The same for a NaN that is not written in the filter: it comes from the context or out of a calculation.
    [ConformanceFact]
    public void ANaNFromTheContextOrACalculationIsRefusedInMemoryAsALiteralIs()
    {
        var model = Model();
        Seed(model, 14, Fill);
        using var space = Open(model);
        var loaded = space.Query<EqRow>().ToList();
        var info = model.FindEntity(typeof(EqRow))!; // Safe: the module registers EqRow.
        var context = SpoExecutionContext.Create(b => b.SetItem("nan", double.NaN));
        var nan = double.NaN;
        var infinity = double.PositiveInfinity;
        SpoFilter[] fromContext =
        [
            SpoFilter.FromLambda<EqRow>(x => x.Ratio == SpoFilterContext.Item<double>("nan")),
            SpoFilter.FromLambda<EqRow>(x => x.Ratio != SpoFilterContext.Item<double>("nan")),
            SpoFilter.FromLambda<EqRow>(x => x.Ratio < SpoFilterContext.Item<double>("nan")),
        ];
        SpoFilter[] computed =
        [
            SpoFilter.FromLambda<EqRow>(x => x.Ratio + nan > 0),
            SpoFilter.FromLambda<EqRow>(x => x.Ratio * infinity > 0), // zero times infinity
        ];
        foreach (var filter in fromContext.Concat(computed))
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => Runner.Memory(filter, info, loaded, context)).Code);
        // PostgreSQL holds NaN, so SQL can send it; a remote ObjectSpace takes no context value in a filter at all.
        if (model.Provider.Name != "PostgreSQL" && !remote)
        {
            using var withContext = Db.OpenObjectSpace(model, context);
            foreach (var filter in fromContext)
                Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => withContext.Query<EqRow>().Where(filter).ToList()).Code);
        }

        // Nothing else changes: an ordinary context value and calculation answer as before.
        var ordinary = SpoExecutionContext.Create(b => b.SetItem("nan", 1.5));
        foreach (var filter in (SpoFilter[])[fromContext[0], SpoFilter.FromLambda<EqRow>(x => x.Ratio + 1 > 0)])
            Assert.NotEmpty(Runner.Memory(filter, info, loaded, ordinary));
    }

    // An enum value outside the declared names works in a filter made in code, as in a query; it has no name, so no JSON or wire form.
    [ConformanceFact]
    public void ListsWithEnumValuesOutsideTheDeclaredNamesSelectTheRowsOfTheQuery()
    {
        var model = Model();
        var created = Seed(model, 14, Fill);
        using var space = Open(model);
        List<EqState> states = [.. Enumerable.Range(2000, 900).Select(i => (EqState)i), EqState.One];
        List<EqState> camel = [.. states];
        EqState[] few = [(EqState)7, EqState.Minus];
        (Expression<Func<EqRow, bool>> Lambda, bool ByName)[] lambdas =
        [
            (x => states.Contains(x.State), false), (x => !states.Contains(x.State), false), (x => camel.Contains(x.Camel), true),
            (x => few.Contains(x.State), false), (x => !few.Contains(x.State), false),
        ];
        foreach (var (lambda, byName) in lambdas)
        {
            var expected = created.Where(lambda.Compile()).Select(r => r.Tag).Order().ToArray();
            Assert.NotEmpty(expected);
            var queried = Outcome(() => space.Query<EqRow>().Where(lambda).ToList());
            var filter = SpoFilter.FromLambda(lambda);
            var filtered = Outcome(() => space.Query<EqRow>().Where(filter).ToList());
            Assert.Equal(queried, filtered);
            // Stored as a number, the value is just a number: the rows are those of the lambda. Only a name-stored column may refuse it.
            if (!byName || !queried.StartsWith("Spo", StringComparison.Ordinal))
                Assert.Equal(string.Join(",", expected), queried);
            Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => filter.ToJson()).Code);
        }

        // Stored by name, a value without a name may be refused; the query and the filter then agree on that.
        static string Outcome(Func<List<EqRow>> read)
        {
            try
            {
                return string.Join(",", read().Select(r => r.Tag).Order());
            }
            catch (Exception failure) when (failure.GetType().Namespace!.StartsWith("Frelis.SPO", StringComparison.Ordinal)) // Safe: every exception type here has a namespace.
            {
                return failure.GetType().Name;
            }
        }
    }

    private static readonly SpoFilterOptions Large = new() { MaxInputLength = 1_000_000, MaxListItems = 10_000 };

    // A list too long for one parameter per value goes as the query's own list does.
    [ConformanceFact]
    public void LongListsOfEveryTypeSelectTheRowsOfTheQuery()
    {
        var model = Model();
        var created = Seed(model, 14, Fill);
        using var space = Open(model);
        var start = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var many = Enumerable.Range(0, 900).ToList();
        List<decimal?> amounts = [.. many.Select(i => (decimal?)(i + 0.25m)), 1.5m, null];
        List<double?> ratios = [.. many.Select(i => (double?)(i + 0.25)), 1.5];
        List<DateOnly?> days = [.. many.Select(i => (DateOnly?)new DateOnly(2000, 1, 1).AddDays(i)), new DateOnly(1970, 1, 1)];
        List<TimeOnly?> times = [.. many.Select(i => (TimeOnly?)new TimeOnly(1, 0).Add(TimeSpan.FromSeconds(i))), TimeOnly.MinValue];
        List<DateTime?> moments = [.. many.Select(i => (DateTime?)start.AddDays(i)), Noon];
        List<DateTimeOffset?> instants = [.. many.Select(i => (DateTimeOffset?)new DateTimeOffset(start.AddDays(i))), Instants[3]];

        Expression<Func<EqRow, bool>>[] lambdas =
        [
            x => amounts.Contains(x.Amount), x => !amounts.Contains(x.Amount), x => ratios.Contains(x.Ratio), x => days.Contains(x.OnDay),
            x => times.Contains(x.AtTime), x => moments.Contains(x.Moment), x => instants.Contains(x.Instant),
        ];
        foreach (var lambda in lambdas)
        {
            var expected = created.Where(lambda.Compile()).Select(r => r.Tag).Order().ToArray();
            Assert.NotEmpty(expected);
            var filter = SpoFilter.FromLambda(lambda);
            var direct = space.Query<EqRow>().Where(lambda).ToList().Select(r => r.Tag).Order().ToArray();
            Assert.Equal(expected, direct);
            Assert.True(expected.SequenceEqual(space.Query<EqRow>().Where(filter).ToList().Select(r => r.Tag).Order()), $"{lambda} on {model.Provider.Name}");
            // The same shape again with other values, so a cached plan binds the new list.
            Assert.True(expected.SequenceEqual(space.Query<EqRow>().Where(SpoFilter.FromJson<EqRow>(filter.ToJson(), Large)).ToList().Select(r => r.Tag).Order()), $"{lambda} from JSON on {model.Provider.Name}");
        }
    }

    [ConformanceFact]
    public void TheCombinatorsOfTheModelAgree()
    {
        var model = Model();
        Seed(model, 14, Fill);
        using var space = Open(model);
        var runner = new Runner(this, model, space);
        var loaded = runner.All();
        var high = SpoFilter.FromLambda<EqRow>(x => x.Small > 0);
        var noted = SpoFilter.FromLambda<EqRow>(x => x.Note != null);
        foreach (var filter in (SpoFilter[])[high.And(noted), high.Or(noted), high.Not(), noted.Not().And(high.Or(SpoFilter.False)), SpoFilter.True,
            SpoFilter.False, SpoFilter.True.Not(), SpoFilter.False.Or(high)])
            Assert.Equal(runner.Sql(filter, null), Runner.Memory(filter, runner.Info, loaded, null));
    }

    [ConformanceFact]
    public void ContextValuesAgreeWithAFullAnEmptyAndNoContext() => SqlEqualsMemory(
        x => x.Note == SpoFilterContext.UserId, x => x.Note != SpoFilterContext.UserId, x => x.Title == SpoFilterContext.UserId,
        x => x.Code == SpoFilterContext.TenantId, x => x.Code != SpoFilterContext.TenantId, x => x.Branch == SpoFilterContext.CurrentCompanyId,
        x => x.Branch != SpoFilterContext.CurrentCompanyId, x => SpoFilterContext.ActiveCompanyIds.Contains(x.Code),
        x => !SpoFilterContext.ActiveCompanyIds.Contains(x.Code), x => SpoFilterContext.ActiveCompanyIds.Contains(x.Branch!.Value),
        x => SpoFilterContext.Roles.Contains(x.Title), x => !SpoFilterContext.Roles.Contains(x.Note!), x => SpoFilterContext.Roles.Contains("Admin"),
        x => SpoFilterContext.ActiveCompanyIds.Contains(BranchB) && x.Flag, x => SpoFilterContext.UserId == null || x.Small > 1,
        x => SpoFilterContext.TenantId != null, x => x.Small <= SpoFilterContext.Item<int>("small"), x => x.Big > SpoFilterContext.Item<long>("big"),
        x => x.Ratio == SpoFilterContext.Item<double>("ratio"), x => x.Amount >= SpoFilterContext.Item<decimal>("amount"),
        x => x.Moment < SpoFilterContext.Item<DateTime>("moment"), x => x.Instant == SpoFilterContext.Item<DateTimeOffset>("instant"),
        x => x.OnDay >= SpoFilterContext.Item<DateOnly>("day"), x => x.AtTime < SpoFilterContext.Item<TimeOnly>("time"),
        x => x.State == SpoFilterContext.Item<EqState>("state"), x => x.Camel != SpoFilterContext.Item<EqState>("state"),
        x => x.Flag == SpoFilterContext.Item<bool>("flag"), x => x.Code == SpoFilterContext.Item<Guid>("code"),
        x => x.Title == SpoFilterContext.Item<string>("title"), x => x.Title.StartsWith(SpoFilterContext.Item<string>("title")!, StringComparison.Ordinal),
        x => x.Note!.Contains(SpoFilterContext.UserId!), x => SpoFilterContext.Item<string>("title") == null,
        x => x.Small == SpoFilterContext.Item<int>("missing"));

    [ConformanceFact]
    public void OriginalValuesMatchTheRowsTheDatabaseStillHolds()
    {
        var model = Model();
        Seed(model, 14, Fill);
        using var space = Open(model);
        var runner = new Runner(this, model, space);
        var loaded = runner.All();
        var customers = space.Query<EqCustomer>().ToDictionary(c => c.Id);
        // Every row takes the values of the next row in memory; the database keeps the old ones until a commit.
        foreach (var row in loaded)
            Fill(row, row.Tag + 1, customers);
        Expression<Func<EqRow, bool>>[] lambdas =
        [
            x => x.Title == "a", x => x.Note == null, x => x.Small < 0, x => x.Big >= 0, x => x.Ratio > 0, x => x.Amount == 0.01m, x => x.Moment < Noon,
            x => x.Instant == null, x => x.OnDay != null, x => x.AtTime == TimeOnly.MinValue, x => x.Branch == BranchA, x => x.State > EqState.Zero,
            x => x.Camel == EqState.One, x => x.Pascal == null, x => x.Flag, x => x.MaybeFlag != false, x => x.Customer!.Id == CustomerTwo,
            x => x.Title.Contains("a"),
        ];
        var differs = 0;
        foreach (var lambda in lambdas)
        {
            var filter = SpoFilter.FromLambda(lambda);
            var sql = runner.Sql(filter, null);
            Assert.True(sql.SequenceEqual(Runner.Memory(filter, runner.Info, loaded, null, original: true)), $"{lambda} (original) on {model.Provider.Name}");
            if (!sql.SequenceEqual(Runner.Memory(filter, runner.Info, loaded, null)))
                differs++;
        }
        // The current values select other rows for most filters: the original ones were really read from the old-value store.
        Assert.True(differs > lambdas.Length / 2, $"{differs} of {lambdas.Length}");
    }

    [ConformanceTheory]
    [InlineData(20261117)]
    [InlineData(491)]
    [InlineData(6)]
    public void RandomTreesOverRandomRowsAgree(int seed)
    {
        var random = new Random(seed);
        var model = Model();
        Seed(model, 30, (row, _, customers) => Fill(row, random, customers));
        using var space = Open(model);
        var runner = new Runner(this, model, space);
        var loaded = runner.All();
        var contexts = (ISpoExecutionContext?[])[FullContext(), EmptyContext, null];
        for (var i = 0; i < 120; i++)
        {
            var filter = new SpoFilter(typeof(EqRow), RandomTrees.Node(random, 4));
            var context = contexts[i % contexts.Length];
            var sql = runner.Sql(filter, context);
            var memory = Runner.Memory(filter, runner.Info, loaded, context);
            Assert.True(sql.SequenceEqual(memory),
                $"seed {seed}, tree {i} on {model.Provider.Name}: {filter}; SQL [{string.Join(", ", sql)}], memory [{string.Join(", ", memory)}]");
        }
    }

    /// <summary>Random filter trees within the subset the lambda builder accepts, with values from the row lists so equalities hit.</summary>
    private static class RandomTrees
    {
        private static readonly SpoComparisonOperator[] Equality = [SpoComparisonOperator.Equal, SpoComparisonOperator.NotEqual];
        private static readonly SpoComparisonOperator[] All = Enum.GetValues<SpoComparisonOperator>();

        // A field: its name, the literals a comparison takes (as the builder captures them), and the operators it allows.
        private static readonly (string Field, object[] Values, SpoComparisonOperator[] Operators)[] Fields =
        [
            ("Title", [.. Titles], Equality),
            ("Note", [.. Notes.OfType<string>(), "zz"], Equality),
            ("Small", [.. Smalls.Cast<object>()], All),
            ("Big", [.. Bigs.OfType<long>().Cast<object>()], All),
            ("Ratio", [.. Ratios.OfType<double>().Cast<object>()], All),
            ("Amount", [.. Amounts.OfType<decimal>().Cast<object>()], All),
            ("Moment", [.. Moments.OfType<DateTime>().Cast<object>()], All),
            ("Instant", [.. Instants.OfType<DateTimeOffset>().Cast<object>()], All),
            ("OnDay", [.. Days.OfType<DateOnly>().Cast<object>()], All),
            ("AtTime", [.. Times.OfType<TimeOnly>().Cast<object>()], All),
            ("Code", [.. Codes.Cast<object>()], Equality),
            ("Branch", [.. Branches.OfType<Guid>().Cast<object>()], Equality),
            // C# compares an enum as its integer, which is what the builder captures.
            ("State", [-1, 0, 1, 1000], All),
            ("MaybeState", [-1, 0, 1, 1000], All),
            ("Camel", [-1, 0, 1, 1000], Equality),
            ("Pascal", [-1, 0, 1, 1000], Equality),
            ("Flag", [true, false], Equality),
            ("MaybeFlag", [true, false], Equality),
            ("Customer", [CustomerOne, CustomerTwo], Equality),
            ("Blob", [Hash, NearHash, Array.Empty<byte>(), new byte[] { 0 }, new byte[] { 0, 0 }], Equality),
        ];

        private static readonly string[] Nullable = ["Note", "Big", "Ratio", "Amount", "Moment", "Instant", "OnDay", "AtTime", "Branch", "MaybeState", "Pascal", "MaybeFlag", "Customer", "Blob"];

        private static readonly (string Field, object[] Values)[] Sets =
        [
            ("Title", [.. Titles]), ("Note", [.. Notes.OfType<string>()]), ("Small", [.. Smalls.Cast<object>()]),
            ("Big", [.. Bigs.OfType<long>().Cast<object>()]), ("Code", [.. Codes.Cast<object>()]), ("Branch", [.. Branches.OfType<Guid>().Cast<object>()]),
        ];

        private static readonly SpoFilterContextValue UserId = new(SpoFilterContextKind.UserId, typeof(string));
        private static readonly SpoFilterContextValue TenantId = new(SpoFilterContextKind.TenantId, typeof(Guid));
        private static readonly SpoFilterContextValue CurrentCompanyId = new(SpoFilterContextKind.CurrentCompanyId, typeof(Guid));
        private static readonly SpoFilterContextValue ActiveCompanyIds = new(SpoFilterContextKind.ActiveCompanyIds, typeof(Guid));
        private static readonly SpoFilterContextValue Roles = new(SpoFilterContextKind.Roles, typeof(string));

        public static SpoFilterNode Node(Random random, int depth)
        {
            if (depth > 1)
            {
                switch (random.Next(5))
                {
                    case 0:
                        return new SpoFilterAnd(Node(random, depth - 1), Node(random, depth - 1));
                    case 1:
                        return new SpoFilterOr(Node(random, depth - 1), Node(random, depth - 1));
                    case 2:
                        return new SpoFilterNot(Node(random, depth - 1));
                }
            }
            return Leaf(random);
        }

        private static T Pick<T>(Random random, IReadOnlyList<T> items) => items[random.Next(items.Count)];

        private static SpoFilterNode Leaf(Random random)
        {
            switch (random.Next(12))
            {
                case 0:
                    return new SpoFilterNullCheck(Pick(random, Nullable), random.Next(2) == 0);
                case 1:
                {
                    var field = Pick(random, Sets);
                    var values = field.Values.Where(_ => random.Next(3) == 0);
                    return new SpoFilterIn(field.Field, FilterValues.Set(values));
                }
                case 2:
                {
                    var kind = Pick(random, Enum.GetValues<SpoStringMatchKind>());
                    var text = Pick(random, (string[])["", "a", "A", "é", "\U0001F600", "%", "_", "'", " ", "中", "x"]);
                    return new SpoFilterStringMatch(random.Next(2) == 0 ? "Title" : "Note", kind, new SpoFilterLiteral(text));
                }
                case 3:
                    return Pick(random, (SpoFilterNode[])
                    [
                        new SpoFilterComparison("Note", Pick(random, Equality), UserId),
                        new SpoFilterComparison("Title", Pick(random, Equality), UserId),
                        new SpoFilterComparison("Code", Pick(random, Equality), TenantId),
                        new SpoFilterComparison("Branch", Pick(random, Equality), CurrentCompanyId),
                        new SpoFilterIn("Code", ActiveCompanyIds),
                        new SpoFilterIn("Branch", ActiveCompanyIds),
                        new SpoFilterIn("Title", Roles),
                        new SpoFilterIn("Note", Roles),
                        new SpoFilterContextNullCheck(UserId, random.Next(2) == 0),
                        new SpoFilterContextContains(Roles, "Admin"),
                        new SpoFilterContextContains(ActiveCompanyIds, BranchC),
                        new SpoFilterComparison("Blob", Pick(random, Equality), new SpoFilterContextValue(SpoFilterContextKind.Item, typeof(byte[]), "hash")),
                        new SpoFilterComparison("Small", Pick(random, All), new SpoFilterContextValue(SpoFilterContextKind.Item, typeof(int), "small")),
                        new SpoFilterComparison("Moment", Pick(random, All), new SpoFilterContextValue(SpoFilterContextKind.Item, typeof(DateTime), "moment")),
                        new SpoFilterStringMatch("Title", SpoStringMatchKind.StartsWith, new SpoFilterContextValue(SpoFilterContextKind.Item, typeof(string), "title")),
                    ]);
                case 4:
                    return random.Next(2) == 0 ? SpoFilterConstant.TrueNode : SpoFilterConstant.FalseNode;
                default:
                {
                    var (field, values, operators) = Pick(random, Fields);
                    return new SpoFilterComparison(field, Pick(random, operators), new SpoFilterLiteral(Pick(random, values)));
                }
            }
        }
    }
}
