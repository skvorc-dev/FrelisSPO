using BenchmarkDotNet.Attributes;

namespace Frelis.SPO.Benchmarks;

// The write scenarios of the line-of-business suite (card P1.F6.1): a commit of one changed object and a commit of ten new ones, each in a new
// ObjectSpace. The rows a run adds stay in its own database, which the run deletes.

/// <summary>Load one object, change one field, commit.</summary>
public class LobCommitOneBenchmarks : LobBenchmarkBase
{
    private long counter;

    // A new value on every call, so every commit is a real change.
    private string Next(string by) => $"Changed by {by} {Interlocked.Increment(ref counter)}";

    private void Check(string description, string what)
    {
        using var space = Env.Open();
        Expect(Env.Ops.DescriptionOf(space, Env.TargetKey), description, what);
    }

    protected override void Verify()
    {
        var text = Next("FrankenSPO");
        FrankenSPOWith(text);
        Check(text, "the description after the FrankenSPO commit");
        if (Provider != LobProvider.Sqlite)
            return;
        text = Next("EFCore");
        EfSide!.CommitOne(Env.TargetKey, text);
        Check(text, "the description after the EF Core commit");
        text = Next("Dapper");
        DapperSide!.CommitOne(Env.TargetKey, text);
        Check(text, "the description after the Dapper commit");
    }

    private void FrankenSPOWith(string description)
    {
        using var space = Env.Open();
        Env.Ops.CommitOne(space, Env.TargetKey, description);
    }

    [Benchmark(Baseline = true)]
    public void FrankenSPO() => FrankenSPOWith(Next("FrankenSPO"));

    [Benchmark]
    public void EFCore() => EfSide!.CommitOne(Env.TargetKey, Next("EFCore"));

    [Benchmark]
    public void Dapper() => DapperSide!.CommitOne(Env.TargetKey, Next("Dapper"));
}

/// <summary>Create ten objects and commit.</summary>
public class LobCommitTenBenchmarks : LobBenchmarkBase
{
    // The values start above the seeded ones, so a row added by a run is never confused with a seeded one.
    private int next = 10_000;

    private int Next() => Interlocked.Add(ref next, 10) - 10;

    private int Count()
    {
        using var space = Env.Open();
        return Env.Ops.CountItems(space);
    }

    protected override void Verify()
    {
        var before = Count();
        FrankenSPO();
        Expect(Count(), before + 10, "the number of items after the FrankenSPO commit");
        if (Provider != LobProvider.Sqlite)
            return;
        EFCore();
        Expect(Count(), before + 20, "the number of items after the EF Core commit");
        Dapper();
        Expect(Count(), before + 30, "the number of items after the Dapper commit");
    }

    [Benchmark(Baseline = true)]
    public void FrankenSPO()
    {
        using var space = Env.Open();
        Env.Ops.CommitTen(space, Next());
    }

    [Benchmark]
    public void EFCore() => EfSide!.CommitTen(Next());

    [Benchmark]
    public void Dapper() => DapperSide!.CommitTen(Next());
}
