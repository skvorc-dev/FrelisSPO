#pragma warning disable SPO0047 // These tests evaluate objects on their own, without an ObjectSpace: every 'new' on an entity class here is on purpose.
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public sealed class UfModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [UfCustomer.SpoMetadata, UfTask.SpoMetadata];
}

/// <summary>
/// The in-memory evaluator of <see cref="SpoFilter"/> (card P1.F10.6b): the rules of the SQL rendering on one object, C# semantics made
/// two-valued, original values, and no allocation per evaluation. The equivalence with SQL is the conformance suite's.
/// </summary>
public sealed class SpoFilterEvaluatorTests
{
    private static readonly Guid BranchA = new("0199c100-0000-7000-8000-0000000000a1");
    private static readonly Guid BranchB = new("0199c100-0000-7000-8000-0000000000b2");
    private static readonly Guid CustomerKey = new("0199c100-0000-7000-8000-0000000000f1");
    private static readonly DateTime Noon = new(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);

    private static readonly SpoModel Model = new SpoModelBuilder().AddModule<UfModule>().Build(new StubProvider());

    private static EntityInfo Info(SpoModel? model = null) => (model ?? Model).FindEntity(typeof(UfTask))!; // Safe: the module registers UfTask.

    private static bool Matches(SpoFilter filter, UfTask task, ISpoExecutionContext? context = null, bool original = false) =>
        FilterEvaluator.Create(filter, Info()).Matches(task, context, original);

    private static UfTask[] Tasks()
    {
        var customer = new UfCustomer { Id = CustomerKey, Name = "c" };
        return
        [
            new UfTask { Title = "alpha", Rank = 1, Level = UfLevel.Low, Active = true },
            new UfTask { Title = "Alpha", Note = "", Rank = -3, Size = long.MinValue, Due = Noon.AddDays(-1), Branch = BranchA, Level = UfLevel.High, Customer = customer },
            new UfTask { Title = "čaj", Note = "it's -- ; x", Rank = int.MaxValue, Size = long.MaxValue, Due = Noon, Branch = BranchB, Code = BranchA, Active = true },
            new UfTask { Title = "", Note = "Ü\U0001F600", Rank = int.MinValue, Size = 0, Due = Noon.AddTicks(10), Level = UfLevel.High },
        ];
    }

    // The evaluator agrees with the compiled lambda on every object: C#'s own answer, which SQL must give as well (D-46).
    private static void AgreesWithCSharp(params Expression<Func<UfTask, bool>>[] lambdas)
    {
        var tasks = Tasks();
        foreach (var lambda in lambdas)
        {
            var compiled = lambda.Compile();
            var evaluator = FilterEvaluator.Create(SpoFilter.FromLambda(lambda), Info());
            foreach (var task in tasks)
                Assert.True(compiled(task) == evaluator.Matches(task, null), $"{lambda} on '{task.Title}'");
        }
    }

    [Fact]
    public void EachComparisonAndNullCheckAgreesWithCSharp() => AgreesWithCSharp(
        x => x.Title == "alpha", x => x.Title != "alpha", x => x.Title == "", x => x.Note == null, x => x.Note != null, x => x.Note == "",
        x => x.Rank < 1, x => x.Rank <= 1, x => x.Rank > 1, x => x.Rank >= 1, x => x.Rank == int.MinValue, x => x.Rank > int.MaxValue - 1,
        x => x.Size < 0, x => x.Size >= 0, x => x.Size == null, x => x.Size != null, x => x.Size.HasValue, x => !x.Size.HasValue,
        x => x.Size == long.MaxValue, x => x.Size <= long.MinValue, x => x.Size > 3,
        x => x.Due < Noon, x => x.Due <= Noon, x => x.Due > Noon, x => x.Due == Noon, x => x.Due != Noon, x => x.Due == null,
        x => x.Code == BranchA, x => x.Code != BranchA, x => x.Branch == BranchB, x => x.Branch != BranchB, x => x.Branch == null,
        x => x.Level == UfLevel.High, x => x.Level != UfLevel.High, x => x.Level > UfLevel.Low, x => x.Level <= UfLevel.Low,
        x => x.Active, x => !x.Active, x => x.Active == false,
        x => x.Customer == null, x => x.Customer != null, x => x.Customer != null && x.Customer.Id == CustomerKey,
        x => x.Customer == null || x.Customer.Id != CustomerKey);

    [Fact]
    public void BytesCompareByteByByteAndNullFollowsCSharpAsInSql()
    {
        byte[] hash = [.. Enumerable.Range(0, 32).Select(i => (byte)(i * 7))];
        byte[] near = [.. hash[..^1], (byte)(hash[^1] ^ 1)];
        byte[] longer = [.. hash, 0];
        byte[]?[] stored = [[.. hash], near, longer, [], null, [0]]; // a copy of the hash: equal by content, not by reference
        var tasks = stored.Select(data => new UfTask { Title = "t", Data = data }).ToArray();
        byte[]? none = null;
        byte[] empty = [];
        (Expression<Func<UfTask, bool>> Lambda, bool[] Expected)[] cases =
        [
            (x => x.Data == hash, [true, false, false, false, false, false]),
            (x => x.Data != hash, [false, true, true, true, true, true]), // != keeps the null row (D-46)
            (x => x.Data == empty, [false, false, false, true, false, false]), // empty is a value, not null
            (x => x.Data == none, [false, false, false, false, true, false]),
            (x => x.Data != null, [true, true, true, true, false, true]),
            (x => x.Data == near || x.Data == longer, [false, true, true, false, false, false]),
        ];
        foreach (var (lambda, expected) in cases)
        {
            var evaluator = FilterEvaluator.Create(SpoFilter.FromLambda(lambda), Info());
            Assert.Equal(expected, tasks.Select(task => evaluator.Matches(task, null)));
        }
    }

    [Fact]
    public void OrderingOnBytesIsRefusedAsTheSqlRenderingRefusesIt()
    {
        var ordered = new SpoFilter(typeof(UfTask), new SpoFilterComparison("Data", SpoComparisonOperator.GreaterThan, new SpoFilterLiteral(new byte[] { 1 })));
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => FilterEvaluator.Create(ordered, Info()));
        Assert.Equal("SPO1013", ex.Code);
        Assert.Equal("Data (byte[])", ex.Operator);
    }

    [Fact]
    public void StringMatchesAreOrdinalAndANullFieldMatchesNothing() => AgreesWithCSharp(
        x => x.Title.StartsWith("Al", StringComparison.Ordinal), x => x.Title.StartsWith("al", StringComparison.Ordinal),
        x => x.Title.EndsWith("a", StringComparison.Ordinal), x => x.Title.Contains("ph"), x => x.Title.Contains("č"), x => x.Title.Contains(""),
        x => x.Note != null && x.Note.Contains("'"), x => x.Note != null && x.Note.EndsWith("\U0001F600", StringComparison.Ordinal),
        x => x.Note != null && x.Note.StartsWith("", StringComparison.Ordinal));

    [Fact]
    public void CombinatorsAndSetsAgreeWithCSharp()
    {
        Guid[] branches = [BranchA, BranchB];
        List<Guid?> withNull = [BranchB, null];
        string[] titles = ["alpha", "čaj", "nope"];
        int[] none = [];
        long[] sizes = [0, long.MaxValue];
        AgreesWithCSharp(
            x => x.Rank > 0 && x.Active, x => x.Rank > 0 || x.Active, x => !(x.Rank > 0 && x.Active), x => !(x.Note == null || x.Rank < 0),
            x => withNull.Contains(x.Branch), x => !withNull.Contains(x.Branch),
            x => true, x => false, x => x.Rank > 0 && false || x.Active);

        // C# may bind array Contains to a span overload that the expression interpreter cannot invoke.
        // Keep those expression shapes and assert the results directly.
        (Expression<Func<UfTask, bool>> Lambda, bool[] Expected)[] sets =
        [
            (x => branches.Contains(x.Code), [false, false, true, false]),
            (x => !branches.Contains(x.Code), [true, true, false, true]),
            (x => titles.Contains(x.Title), [true, false, true, false]),
            (x => !titles.Contains(x.Title), [false, true, false, true]),
            (x => none.Contains(x.Rank), [false, false, false, false]),
            (x => !none.Contains(x.Rank), [true, true, true, true]),
            (x => x.Size.HasValue && sizes.Contains(x.Size.Value), [false, false, true, true]),
        ];
        var tasks = Tasks();
        foreach (var (lambda, expected) in sets)
        {
            var evaluator = FilterEvaluator.Create(SpoFilter.FromLambda(lambda), Info());
            Assert.Equal(expected, tasks.Select(task => evaluator.Matches(task, null)));
        }
    }

    [Fact]
    public void DateTimeMembershipInMemoryUsesBothInstantsAndRefusesAnUnspecifiedKind()
    {
        var local = DateTime.SpecifyKind(Noon, DateTimeKind.Local);
        DateTime?[] windows = [Noon, local];
        var filter = SpoFilter.FromLambda<UfTask>(task => windows.Contains(task.Due));
        Assert.True(Matches(filter, new UfTask { Due = Noon }));
        Assert.True(Matches(filter, new UfTask { Due = local.ToUniversalTime() }));
        Assert.False(Matches(filter, new UfTask { Due = Noon.AddDays(2) }));

        windows = [Noon, DateTime.SpecifyKind(Noon, DateTimeKind.Unspecified)];
        var error = Assert.Throws<SpoQueryNotSupportedException>(() => SpoFilter.FromLambda<UfTask>(task => windows.Contains(task.Due)));
        Assert.Equal(("SPO1013", nameof(UfTask.Due)), (error.Code, error.Operator));
    }

    [Fact]
    public void TheCombinatorsOfTheModelEvaluateLikeTheirOperators()
    {
        var tasks = Tasks();
        var high = SpoFilter.FromLambda<UfTask>(x => x.Rank > 0);
        var active = SpoFilter.FromLambda<UfTask>(x => x.Active);
        foreach (var task in tasks)
        {
            Assert.Equal(task.Rank > 0 && task.Active, Matches(high.And(active), task));
            Assert.Equal(task.Rank > 0 || task.Active, Matches(high.Or(active), task));
            Assert.Equal(!(task.Rank > 0), Matches(high.Not(), task));
            Assert.True(Matches(SpoFilter.True, task));
            Assert.False(Matches(SpoFilter.False.Or(high.And(SpoFilter.False)), task));
        }
    }

    [Fact]
    public void ContextValuesAreReadWhenTheFilterIsUsedAndANullOrEmptyOneMatchesAsSqlDoes()
    {
        var context = SpoExecutionContext.Create(b =>
        {
            b.UserId = "it's -- ; x";
            b.TenantId = BranchA;
            b.CurrentCompanyId = BranchB;
            b.ActiveCompanyIds.Add(BranchA);
            b.Roles.Add("Admin");
            b.Roles.Add("alpha");
            b.SetItem("limit", 1);
            b.SetItem("prefix", "Al");
            b.SetItem("when", Noon.ToLocalTime());
        });
        var tasks = Tasks();
        var current = SpoFilter.FromLambda<UfTask>(x => x.Branch == SpoFilterContext.CurrentCompanyId);
        var tenant = SpoFilter.FromLambda<UfTask>(x => x.Code == SpoFilterContext.TenantId);
        var active = SpoFilter.FromLambda<UfTask>(x => SpoFilterContext.ActiveCompanyIds.Contains(x.Branch!.Value));
        var roles = SpoFilter.FromLambda<UfTask>(x => SpoFilterContext.Roles.Contains(x.Title));
        var admin = SpoFilter.FromLambda<UfTask>(x => SpoFilterContext.Roles.Contains("Admin") || x.Rank == 1);
        var limit = SpoFilter.FromLambda<UfTask>(x => x.Rank <= SpoFilterContext.Item<int>("limit"));
        var prefix = SpoFilter.FromLambda<UfTask>(x => x.Title.StartsWith(SpoFilterContext.Item<string>("prefix")!, StringComparison.Ordinal));
        var user = SpoFilter.FromLambda<UfTask>(x => x.Note == SpoFilterContext.UserId);
        var userSet = SpoFilter.FromLambda<UfTask>(x => SpoFilterContext.UserId != null);
        var when = SpoFilter.FromLambda<UfTask>(x => x.Due >= SpoFilterContext.Item<DateTime>("when"));

        string[] Titles(SpoFilter filter, ISpoExecutionContext? c) => [.. tasks.Where(t => Matches(filter, t, c)).Select(t => t.Title)];

        Assert.Equal(["čaj"], Titles(current, context));
        Assert.Equal(["čaj"], Titles(tenant, context));
        // The active companies include the current one.
        Assert.Equal(["Alpha", "čaj"], Titles(active, context));
        Assert.Equal(["alpha"], Titles(roles, context));
        Assert.Equal(4, Titles(admin, context).Length);
        Assert.Equal(["alpha", "Alpha", ""], Titles(limit, context));
        Assert.Equal(["Alpha"], Titles(prefix, context));
        Assert.Equal(["čaj"], Titles(user, context));
        Assert.Equal(4, Titles(userSet, context).Length);
        // A local time is compared as the UTC instant it is.
        Assert.Equal(["čaj", ""], Titles(when, context));

        // Without a context: a null value is a null check, an empty set matches nothing, a missing item compares as null.
        Assert.Equal(["alpha", ""], Titles(current, null));
        Assert.Empty(Titles(tenant, null));
        Assert.Empty(Titles(active, null));
        Assert.Empty(Titles(roles, null));
        Assert.Equal(["alpha"], Titles(admin, null));
        Assert.Empty(Titles(limit, null));
        Assert.Empty(Titles(prefix, null));
        Assert.Equal(["alpha"], Titles(user, null));
        Assert.Equal(["Alpha", "čaj", ""], Titles(user.Not(), null));
        Assert.Empty(Titles(userSet, null));
        Assert.Empty(Titles(when, null));
        // An item of another type than the field is missing, as TryGetItem defines it.
        var wrongType = SpoExecutionContext.Create(b => b.SetItem("limit", "1"));
        Assert.Empty(Titles(limit, wrongType));
    }

    [Fact]
    public void OriginalValuesAreTheValuesBeforeTheFirstChange()
    {
        var task = new UfTask { Title = "old", Rank = 1, Branch = BranchA };
        task.SpoAcceptChanges();
        task.Title = "new";
        task.Rank = 2;
        task.Rank = 3;
        task.Branch = null;
        var filter = SpoFilter.FromLambda<UfTask>(x => x.Title == "old" && x.Rank == 1 && x.Branch == BranchA);
        Assert.True(Matches(filter, task, original: true));
        Assert.False(Matches(filter, task));
        Assert.True(Matches(SpoFilter.FromLambda<UfTask>(x => x.Title == "new" && x.Rank == 3 && x.Branch == null), task));
        // A field set back to its value still reads that value.
        task.Rank = 1;
        Assert.True(Matches(SpoFilter.FromLambda<UfTask>(x => x.Rank == 1), task));
        Assert.True(Matches(SpoFilter.FromLambda<UfTask>(x => x.Rank == 1), task, original: true));
    }

    [Fact]
    public void AnUnspecifiedTimeIsRefusedWhenTheFilterReadsItAndALocalOneIsConverted()
    {
        var unspecified = new UfTask { Due = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Unspecified) };
        var due = SpoFilter.FromLambda<UfTask>(x => x.Due < Noon);
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => Matches(due, unspecified));
        Assert.Equal("SPO1013", ex.Code);
        // A filter that does not read the field does not care.
        Assert.True(Matches(SpoFilter.FromLambda<UfTask>(x => x.Rank == 0), unspecified));
        // A null check reads no time.
        Assert.False(Matches(SpoFilter.FromLambda<UfTask>(x => x.Due == null), unspecified));

        var local = new UfTask { Due = Noon.ToLocalTime() };
        Assert.True(Matches(SpoFilter.FromLambda<UfTask>(x => x.Due == Noon), local));

        var context = SpoExecutionContext.Create(b => b.SetItem("when", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)));
        var byItem = SpoFilter.FromLambda<UfTask>(x => x.Due < SpoFilterContext.Item<DateTime>("when"));
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => Matches(byItem, local, context)).Code);
    }

    [Fact]
    public void AFailedEvaluationLeavesTheNextObjectAndContextIndependent()
    {
        var due = SpoFilter.FromLambda<UfTask>(item => item.Due == SpoFilterContext.Item<DateTime>("when"));
        var evaluator = FilterEvaluator.Create(due, Info());
        var failedObject = EvaluateUnspecifiedTime(evaluator);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var retained = failedObject.IsAlive;

        var next = new UfTask { Due = Noon };
        var current = SpoExecutionContext.Create(context => context.SetItem("when", Noon));
        var different = SpoExecutionContext.Create(context => context.SetItem("when", Noon.AddDays(1)));
        Assert.True(evaluator.Matches(next, current));
        Assert.False(evaluator.Matches(next, different));
        Assert.False(retained);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference EvaluateUnspecifiedTime(FilterEvaluator evaluator)
    {
        var row = new UfTask { Due = DateTime.SpecifyKind(Noon, DateTimeKind.Unspecified) };
        var context = SpoExecutionContext.Create(builder => builder.SetItem("when", Noon));
        Assert.Equal("SPO1013", Assert.Throws<SpoQueryNotSupportedException>(() => evaluator.Matches(row, context)).Code);
        return new WeakReference(row);
    }

    [Fact]
    public void AFailedReadBackDoesNotSwallowTheNextObjectsNotificationOnTheSameThread()
    {
        var info = Info();
        var column = Enumerable.Range(0, info.Table.Columns.Count)
            .Single(index => info.Table.Columns[index].Name == nameof(UfTask.Rank));
        var store = typeof(SpoObjectSpace).GetMethod("StoreDatabaseValues", BindingFlags.NonPublic | BindingFlags.Static)!;
        var failed = new UfTask();
        var deferred = new List<(SPOLiteObject Entity, string Property)>();

        var error = Assert.Throws<TargetInvocationException>(() =>
            store.Invoke(null, [failed, info, new[] { column }, new object?[] { "invalid rank" }, deferred]));
        Assert.IsType<InvalidCastException>(error.InnerException);

        var next = new ReadBackProbe();
        var notifications = new List<string?>();
        next.PropertyChanged += (_, change) => notifications.Add(change.PropertyName);
        next.ReadBack(7);

        Assert.Equal(7, next.Value);
        Assert.Equal(nameof(ReadBackProbe.Value), Assert.Single(notifications));
        Assert.Empty(deferred);
    }

    private sealed class ReadBackProbe : SPOBaseObject
    {
        private int value;

        public int Value => value;

        public void ReadBack(int stored) => SpoStoreDatabaseValue(10, nameof(Value), ref value, stored);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AThousandTermsTranslateWithOneSlotPerTerm(bool conjunction)
    {
        const int count = 1_000;
        var item = Expression.Parameter(typeof(UfTask), "item");
        var rank = Expression.Property(item, nameof(UfTask.Rank));
        Expression body = Expression.Equal(rank, Expression.Constant(0));
        for (var term = 1; term < count; term++)
        {
            var next = Expression.Equal(rank, Expression.Constant(term));
            body = conjunction ? Expression.AndAlso(body, next) : Expression.OrElse(body, next);
        }

        var elapsed = Stopwatch.StartNew();
        var filter = SpoFilter.FromLambda(Expression.Lambda<Func<UfTask, bool>>(body, item));
        var slots = new List<FindSlot>();
        var predicate = FilterRenderer.Render(filter, Info(), null, null, "test provider", slots);

        Assert.NotNull(predicate);
        Assert.Equal(count, slots.Count);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(10), $"Filter translation took {elapsed.Elapsed}.");
    }

    [Fact]
    public void WhatTheRendererRefusesForEveryProviderIsRefusedWhenTheEvaluatorIsMade()
    {
        var textEnums = new SpoModelBuilder().AddModule<UfModule>().UseStorageFormats(new SpoStorageFormats { Enum = SpoEnumFormat.TextPascalCase })
            .Build(new StubProvider());
        var ordered = SpoFilter.FromLambda<UfTask>(x => x.Level > UfLevel.Low);
        var ex = Assert.Throws<SpoQueryNotSupportedException>(() => FilterEvaluator.Create(ordered, Info(textEnums)));
        Assert.Equal("SPO1013", ex.Code);
        Assert.Equal("Level (enum)", ex.Operator);
        // Equality of a text enum is equality of values.
        var equal = FilterEvaluator.Create(SpoFilter.FromLambda<UfTask>(x => x.Level == UfLevel.High), Info(textEnums));
        Assert.Equal([false, true, false, true], Tasks().Select(t => equal.Matches(t, null)));

        // A filter of another entity does not evaluate an object it does not describe, even where the field names agree.
        var customer = SpoFilter.FromLambda<UfCustomer>(x => x.Id == CustomerKey);
        Assert.Throws<ArgumentException>(() => FilterEvaluator.Create(customer, Info()).Matches(Tasks()[0], null));
    }

    [Fact]
    public void TextComparesByCodePointAsTheUtf8BytesDo()
    {
        string[] texts = ["", "a", "A", "a ", "ab", "é", "Ａ", "\U0001F600", "퟿", ""];
        foreach (var a in texts)
            foreach (var b in texts)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(System.Text.Encoding.UTF8.GetBytes(b));
                Assert.Equal(Math.Sign(bytes), Math.Sign(FilterEvaluator.CodePointOrder(a, b)));
            }
        // Where UTF-16 order differs: a surrogate pair is above U+FF21 by code point.
        Assert.True(string.CompareOrdinal("\U0001F600", "Ａ") < 0);
        Assert.True(FilterEvaluator.CodePointOrder("\U0001F600", "Ａ") > 0);
    }

    [Fact]
    public void AnEvaluationWithoutStringMatchesAllocatesNothing()
    {
        Guid[] branches = [BranchA, BranchB];
        var filter = SpoFilter.FromLambda<UfTask>(x =>
            (x.Rank > 0 && x.Title == "čaj" && x.Due <= Noon && x.Level != UfLevel.High && branches.Contains(x.Code))
            || x.Size == null || SpoFilterContext.ActiveCompanyIds.Contains(x.Branch!.Value) || x.Branch == SpoFilterContext.CurrentCompanyId
            || x.Rank == SpoFilterContext.Item<int>("limit") || x.Customer!.Id == CustomerKey || x.Active);
        var context = SpoExecutionContext.Create(b =>
        {
            b.CurrentCompanyId = BranchB;
            b.SetItem("limit", 7);
        });
        var evaluator = FilterEvaluator.Create(filter, Info());
        var tasks = Tasks();
        tasks[2].SpoAcceptChanges();
        tasks[2].Rank = 4;
        var expected = tasks.Select(t => evaluator.Matches(t, context)).ToArray();
        var originals = tasks.Select(t => evaluator.Matches(t, context, original: true)).ToArray();

        // Warm up all evaluation paths before measuring so first-call thread-static storage and JIT compilation settle.
        for (var i = 0; i < 200; i++)
        {
            for (var t = 0; t < tasks.Length; t++)
            {
                Assert.Equal(expected[t], evaluator.Matches(tasks[t], context));
                Assert.Equal(originals[t], evaluator.Matches(tasks[t], context, original: true));
            }
        }

        // Measure around the exact evaluator.Matches calls; under heavy parallel test load, background tiered JIT
        // compilation can still be finishing after 200 warmup rounds. Retry until a round allocates nothing or the warmup budget expires.
        var warmup = Stopwatch.StartNew();
        var lowest = long.MaxValue;
        do
        {
            for (var t = 0; t < tasks.Length; t++)
            {
                _ = evaluator.Matches(tasks[t], context);
                _ = evaluator.Matches(tasks[t], context, original: true);
            }
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                for (var t = 0; t < tasks.Length; t++)
                {
                    _ = evaluator.Matches(tasks[t], context);
                    _ = evaluator.Matches(tasks[t], context, original: true);
                }
            }
            lowest = Math.Min(lowest, GC.GetAllocatedBytesForCurrentThread() - before);
            if (lowest != 0)
                Thread.Yield();
        }
        while (lowest != 0 && warmup.Elapsed < TimeSpan.FromMilliseconds(200));

        Assert.Equal(0, lowest);
    }

    private sealed class StubProvider : ISpoProvider
    {
        public string Name => "Stub";
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;
        public ISpoConnection Open() => throw new InvalidOperationException("opened");
        public ISpoConnection Open(string connectionString) => throw new InvalidOperationException("opened");
    }
}
