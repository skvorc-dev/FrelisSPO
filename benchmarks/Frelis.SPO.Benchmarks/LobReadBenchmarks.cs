using BenchmarkDotNet.Attributes;

namespace Frelis.SPO.Benchmarks;

// The read scenarios of the line-of-business suite (card P1.F6.1). Every class has the methods FrankenSPO (the baseline), EFCore and Dapper that
// the gate script compares; get-by-key adds HandWritten, the ADO.NET floor of the 2x ratio (D-105 (7)).

/// <summary>Get by key in a new ObjectSpace per call.</summary>
public class LobGetByKeyBenchmarks : LobBenchmarkBase
{
    protected override void Verify()
    {
        Expect(FrankenSPO(), LobEnvironment.TargetValue, "FrankenSPO get by key");
        if (Provider != LobProvider.Sqlite)
            return;
        Expect(EFCore(), LobEnvironment.TargetValue, "EF Core get by key");
        Expect(Dapper(), LobEnvironment.TargetValue, "Dapper get by key");
        Expect(HandWritten(), LobEnvironment.TargetValue, "hand-written get by key");
    }

    [Benchmark(Baseline = true)]
    public int FrankenSPO()
    {
        using var space = Env.Open();
        return Env.Ops.GetByKey(space, Env.TargetKey);
    }

    [Benchmark]
    public int EFCore() => EfSide!.GetByKey(Env.TargetKey);

    [Benchmark]
    public int Dapper() => DapperSide!.GetByKey(Env.TargetKey);

    [Benchmark]
    public int HandWritten() => HandWrittenSide!.GetByKey(Env.TargetKey)?.Value ?? -1;
}

/// <summary>A list of 100 rows, tracked.</summary>
public class LobListBenchmarks : LobBenchmarkBase
{
    protected override void Verify()
    {
        Expect(FrankenSPO(), 100, "FrankenSPO list");
        if (Provider != LobProvider.Sqlite)
            return;
        Expect(EFCore(), 100, "EF Core list");
        Expect(Dapper(), 100, "Dapper list");
    }

    [Benchmark(Baseline = true)]
    public int FrankenSPO()
    {
        using var space = Env.Open();
        return Env.Ops.List(space);
    }

    [Benchmark]
    public int EFCore() => EfSide!.List();

    [Benchmark]
    public int Dapper() => DapperSide!.List();
}

/// <summary>A list of 100 rows, read-only (no identity map, no tracking).</summary>
public class LobReadOnlyListBenchmarks : LobBenchmarkBase
{
    protected override void Verify()
    {
        Expect(FrankenSPO(), 100, "FrankenSPO read-only list");
        if (Provider != LobProvider.Sqlite)
            return;
        Expect(EFCore(), 100, "EF Core read-only list");
        Expect(Dapper(), 100, "Dapper read-only list");
    }

    [Benchmark(Baseline = true)]
    public int FrankenSPO()
    {
        using var space = Env.Open();
        return Env.Ops.ReadOnlyList(space);
    }

    [Benchmark]
    public int EFCore() => EfSide!.ReadOnlyList();

    [Benchmark]
    public int Dapper() => DapperSide!.List();
}

/// <summary>Filter, order and a page of 20 rows out of the 1 000 (the page starts at the value 500).</summary>
public class LobPageBenchmarks : LobBenchmarkBase
{
    protected override void Verify()
    {
        Expect(FrankenSPO(), (LobEnvironment.PageSize, 500), "FrankenSPO page");
        if (Provider != LobProvider.Sqlite)
            return;
        Expect(EFCore(), (LobEnvironment.PageSize, 500), "EF Core page");
        Expect(Dapper(), (LobEnvironment.PageSize, 500), "Dapper page");
    }

    [Benchmark(Baseline = true)]
    public (int Count, int First) FrankenSPO()
    {
        using var space = Env.Open();
        return Env.Ops.Page(space);
    }

    [Benchmark]
    public (int Count, int First) EFCore() => EfSide!.Page();

    [Benchmark]
    public (int Count, int First) Dapper() => DapperSide!.Page();
}

/// <summary>Ten owners with their ten children each, loaded together (Include).</summary>
public class LobIncludeBenchmarks : LobBenchmarkBase
{
    private const int Owners = LobEnvironment.OwnerCount;
    private const int Children = LobEnvironment.OwnerCount * LobEnvironment.ChildrenPerOwner;

    protected override void Verify()
    {
        Expect(FrankenSPO(), (Owners, Children), "FrankenSPO include");
        if (Provider != LobProvider.Sqlite)
            return;
        Expect(EFCore(), (Owners, Children), "EF Core include");
        Expect(Dapper(), (Owners, Children), "Dapper include");
    }

    [Benchmark(Baseline = true)]
    public (int Owners, int Children) FrankenSPO()
    {
        using var space = Env.Open();
        return Env.Ops.Include(space);
    }

    [Benchmark]
    public (int Owners, int Children) EFCore() => EfSide!.Include();

    [Benchmark]
    public (int Owners, int Children) Dapper() => DapperSide!.Include();
}
