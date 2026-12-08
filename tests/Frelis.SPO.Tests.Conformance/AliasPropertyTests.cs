using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

public enum AlState
{
    Open,
    Shipped,
    Cancelled,
}

/// <summary>An order with alias properties of every allowed shape (card P1.F5e.2a).</summary>
[SpoEntity("5e1d0a00-1c4b-4f6e-9a01-5e5e5e5e0010")]
public partial class AlOrder : SPOLiteObject<int>
{
    [SpoField(1)] public AlState State { get => field; set => SetPropertyValue(nameof(State), ref field, value); }
    [SpoField(2)] public int Qty { get => GetPropertyValue(nameof(Qty), ref field); set => SetPropertyValue(nameof(Qty), ref field, value); }
    [SpoField(3)] public int? Reserved { get => field; set => SetPropertyValue(nameof(Reserved), ref field, value); }
    [SpoField(4), SpoMaxLength(40)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";
    [SpoField(5)] public bool Paid { get => field; set => SetPropertyValue(nameof(Paid), ref field, value); }

    [SpoAlias] public bool IsOpenUnpaid => State == AlState.Open && !Paid;
    [SpoAlias] public bool IsShort => Reserved < Qty;
    [SpoAlias] public bool IsNotCancelled => State != AlState.Cancelled;
    [SpoAlias] public bool HasNoReservation => Reserved == null;
    [SpoAlias] public bool IsBigOrNotOpen => Qty >= 10 || State != AlState.Open;
    [SpoAlias] public bool NotShort => !(Reserved < Qty);
    [SpoAlias] public bool IsPaid => Paid;
}

public sealed class AliasModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AlOrder.SpoMetadata];
}

/// <summary>A module whose order carries one hand-written alias, for the activation errors.</summary>
public abstract class BrokenAliasModule : ISpoModule
{
    protected abstract AliasMetadata Alias { get; }

    public IEnumerable<EntityMetadata> Entities
    {
        get
        {
            var m = AlOrder.SpoMetadata;
            return [new EntityMetadata(m.Id, m.ClrName, m.Properties, m.CreateInstance, m.TableName) { Aliases = [.. m.Aliases, Alias] }];
        }
    }
}

public sealed class MissingInputAliasModule : BrokenAliasModule
{
    protected override AliasMetadata Alias { get; } =
        new("Broken", typeof(bool), ["Nope"], static () => (Expression<Func<AlOrder, bool>>)(x => x.Qty > 1));
}

public sealed class NameClashAliasModule : BrokenAliasModule
{
    protected override AliasMetadata Alias { get; } =
        new("Qty", typeof(bool), ["Qty"], static () => (Expression<Func<AlOrder, bool>>)(x => x.Qty > 1));
}

public sealed class WrongTypeAliasModule : BrokenAliasModule
{
    protected override AliasMetadata Alias { get; } =
        new("Odd", typeof(bool), ["Qty"], static () => (Expression<Func<AlOrder, int>>)(x => x.Qty));
}

/// <summary>
/// Alias properties (card P1.F5e.2a, D-83): a boolean alias used in a condition is its expression, translated like a condition written out, with the same
/// result as the property in memory, on every provider. Whatever cannot be translated is an error and never a calculation on the client.
/// </summary>
public abstract class AliasPropertyTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private readonly RecordingTrace _trace = new();

    private sealed class DenyQty : ISpoFieldAccess
    {
        public SpoFieldGrant Grant(EntityMetadata type, PropertyMetadata field, SpoOperation operation, ISpoExecutionContext context) =>
            operation == SpoOperation.Read && type.ClrName == AlOrder.SpoMetadata.ClrName && field.ClrName == nameof(AlOrder.Qty) ? SpoFieldGrant.Denied : SpoFieldGrant.Granted;
    }

    private SpoModel Model(Action<SpoModelBuilder>? configure = null)
    {
        var builder = new SpoModelBuilder().AddModule<AliasModule>().UseTablePrefix("al_").UseTrace(_trace);
        configure?.Invoke(builder);
        return builder.Build(NewProvider());
    }

    private ISpoObjectSpace OpenSpace(SpoModel model) =>
        Db.OpenObjectSpace(model, new SpoObjectSpaceOptions { Context = SpoExecutionContext.Create(b => b.UserId = "alice") });

    // Rows with the boundary values the aliases compare: nulls, equal and unequal numbers, every state, both bools.
    private void Seed()
    {
        using var space = OpenSpace(Model());
        var rows = new (AlState State, int Qty, int? Reserved, bool Paid)[]
        {
            (AlState.Open, 5, null, false), (AlState.Open, 5, 5, true), (AlState.Open, 5, 3, false), (AlState.Open, 5, 9, true),
            (AlState.Shipped, 10, null, false), (AlState.Shipped, 9, 9, true), (AlState.Cancelled, 0, 0, false), (AlState.Cancelled, 12, null, true),
            (AlState.Shipped, int.MaxValue, int.MinValue, false), (AlState.Open, int.MinValue, int.MaxValue, true),
        };
        for (var i = 0; i < rows.Length; i++)
        {
            var o = space.CreateObject<AlOrder>(i + 1);
            (o.State, o.Qty, o.Reserved, o.Paid, o.Name) = (rows[i].State, rows[i].Qty, rows[i].Reserved, rows[i].Paid, "n" + i);
        }
        space.CommitChanges();
    }

    private static int[] Ids(IEnumerable<AlOrder> orders) => [.. orders.Select(o => o.Id).Order()];

    public static TheoryData<string> AliasNames => ["IsOpenUnpaid", "IsShort", "IsNotCancelled", "HasNoReservation", "IsBigOrNotOpen", "NotShort", "IsPaid"];

    private static Expression<Func<AlOrder, bool>> Condition(string alias)
    {
        var x = Expression.Parameter(typeof(AlOrder), "x");
        return Expression.Lambda<Func<AlOrder, bool>>(Expression.Property(x, alias), x);
    }

    [ConformanceTheory]
    [MemberData(nameof(AliasNames))]
    public void AnAliasInWhereSelectsTheRowsItsPropertyIsTrueFor(string alias)
    {
        Seed();
        using var space = OpenSpace(Model());
        var all = space.Query<AlOrder>().OrderBy(x => x.Id).ToList();
        var condition = Condition(alias);
        var compiled = condition.Compile();

        Assert.Equal(Ids(all.Where(compiled)), Ids(space.Query<AlOrder>().Where(condition)));
        // Negated and combined with a stored column, the same rows as in memory.
        var negated = Expression.Lambda<Func<AlOrder, bool>>(Expression.Not(condition.Body), condition.Parameters);
        Assert.Equal(Ids(all.Where(negated.Compile())), Ids(space.Query<AlOrder>().Where(negated)));
        Assert.Equal(Ids(all.Where(o => compiled(o) && o.Qty > 4)), Ids(space.Query<AlOrder>().Where(condition).Where(o => o.Qty > 4)));
    }

    [ConformanceFact]
    public void AnAliasIsExpandedToParametersAndNeverToTextValues()
    {
        Seed();
        using var space = OpenSpace(Model());
        _trace.Clear();

        _ = space.Query<AlOrder>().Where(o => o.IsOpenUnpaid && o.Name != "x'; DROP TABLE al_AlOrder; --").ToList();

        var sql = _trace.Entries.Where(e => e.Id == SpoTraceEvent.CommandStart && e.Command is { Operation: SpoTraceOperation.Query }).Select(e => e.Command!.Sql).ToList();
        Assert.NotEmpty(sql);
        Assert.All(sql, text =>
        {
            Assert.DoesNotContain("DROP", text);
            Assert.DoesNotContain("Open", text);
            Assert.DoesNotContain("IsOpenUnpaid", text);
        });
        Assert.Equal(10, space.Query<AlOrder>().Count());
    }

    [ConformanceFact]
    public void AnAliasOverAWithheldFieldIsRefusedAndOneOverGrantedFieldsWorks()
    {
        Seed();
        using var space = OpenSpace(Model(b => b.UseFieldAccess(new DenyQty())));

        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AlOrder>().Where(o => o.IsShort).ToList());
        Assert.Throws<SpoFieldNotGrantedException>(() => space.Query<AlOrder>().Where(o => !o.IsBigOrNotOpen).ToList());
        Assert.Equal(8, space.Query<AlOrder>().Where(o => o.IsNotCancelled).Count());
    }

    [ConformanceFact]
    public void AnAliasWorksInOrderBySelectAndComparisonAsInMemory()
    {
        Seed();
        using var space = OpenSpace(Model());
        var all = space.Query<AlOrder>().OrderBy(o => o.Id).ToList();

        var sorted = space.Query<AlOrder>().OrderBy(o => o.IsShort).ThenBy(o => o.Id).Select(o => o.Id).ToList();
        Assert.Equal(all.OrderBy(o => o.IsShort).ThenBy(o => o.Id).Select(o => o.Id).ToList(), sorted);

        var projected = space.Query<AlOrder>().OrderBy(o => o.Id).Select(o => o.IsPaid).ToList();
        Assert.Equal(all.OrderBy(o => o.Id).Select(o => o.IsPaid).ToList(), projected);

        var compared = space.Query<AlOrder>().Where(o => o.IsPaid == true).OrderBy(o => o.Id).Select(o => o.Id).ToList();
        Assert.Equal(all.Where(o => o.IsPaid).OrderBy(o => o.Id).Select(o => o.Id).ToList(), compared);
    }

    [ConformanceFact]
    public void ChangingAnInputRaisesPropertyChangedForTheAliasesThatReadIt()
    {
        using var space = OpenSpace(Model());
        var order = space.CreateObject<AlOrder>(1);
        var seen = new List<string?>();
        order.PropertyChanged += (_, e) => seen.Add(e.PropertyName);

        order.Qty = 7;
        Assert.Equal(["Qty", "IsShort", "IsBigOrNotOpen", "NotShort"], seen);
        seen.Clear();
        order.Qty = 7; // not a change
        order.Name = "x"; // an input of no alias
        Assert.Equal(["Name"], seen);
        seen.Clear();
        order.Paid = true;
        Assert.Equal(["Paid", "IsOpenUnpaid", "IsPaid"], seen);
    }

    [ConformanceFact]
    public void TheAliasPropertyRunsItsBodyInMemory()
    {
        using var space = OpenSpace(Model());
        var order = space.CreateObject<AlOrder>(1);
        (order.State, order.Qty, order.Reserved) = (AlState.Open, 2, 1);
        Assert.True(order.IsShort);
        Assert.False(order.NotShort);
        order.Reserved = null;
        Assert.False(order.IsShort);
        Assert.True(order.NotShort); // C# lifted comparison: null < 2 is false, so its negation is true
        Assert.True(order.HasNoReservation);
    }

    [ConformanceFact]
    public void AnAliasReadingAMissingPropertyIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<MissingInputAliasModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.AliasInputNotStored, error.Code);
        Assert.Contains("Broken", error.Message);
    }

    [ConformanceFact]
    public void AnAliasWithTheNameOfAStoredPropertyIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<NameClashAliasModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.AliasNameClash, error.Code);
    }

    [ConformanceFact]
    public void AnAliasWhoseExpressionDoesNotReturnItsTypeIsRefusedAtActivation()
    {
        var error = Assert.Throws<SpoModelException>(() => new SpoModelBuilder().AddModule<WrongTypeAliasModule>().Build(NewProvider()));
        Assert.Equal(SpoModelException.AliasInvalid, error.Code);
    }
}
