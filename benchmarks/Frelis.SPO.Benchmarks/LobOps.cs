using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Query;

namespace Frelis.SPO.Benchmarks;

/// <summary>The FrankenSPO side of the line-of-business scenarios for one mode (card P1.F6.1). Each method does the work in the ObjectSpace it is given and returns what the scenario checks.</summary>
internal abstract class LobOps
{
    public abstract void SeedOwner(ISpoObjectSpace space, int index, Guid? company);

    public abstract int GetByKey(ISpoObjectSpace space, Guid key);

    public abstract int List(ISpoObjectSpace space);

    public abstract int ReadOnlyList(ISpoObjectSpace space);

    /// <summary>Filter, order and page: the number of rows and the value of the first row.</summary>
    public abstract (int Count, int First) Page(ISpoObjectSpace space);

    /// <summary>The owners with their children: the number of owners and of children.</summary>
    public abstract (int Owners, int Children) Include(ISpoObjectSpace space);

    public abstract void CommitOne(ISpoObjectSpace space, Guid key, string description);

    public abstract void CommitTen(ISpoObjectSpace space, int start);

    /// <summary>For the checks of the scenarios: the description of the item.</summary>
    public abstract string DescriptionOf(ISpoObjectSpace space, Guid key);

    /// <summary>For the checks of the scenarios: the number of items the ObjectSpace can see.</summary>
    public abstract int CountItems(ISpoObjectSpace space);

    protected static string ItemName(int i) => $"Item {i:D4}";

    protected static string ItemDescription(int i) => $"Description for benchmark item {i:D4}";
}

internal sealed class PlainOps : LobOps
{
    public override void SeedOwner(ISpoObjectSpace space, int index, Guid? company)
    {
        var owner = space.CreateObject<PlainOwner>();
        owner.Name = $"Owner {index:D2}";
        for (var c = 0; c < LobEnvironment.ChildrenPerOwner; c++)
        {
            var child = space.CreateObject<PlainChild>();
            child.Name = $"Child {index:D2}-{c:D2}";
            child.Value = c;
            child.Owner = owner;
        }
    }

    public override int GetByKey(ISpoObjectSpace space, Guid key) => space.GetObjectByKey<BenchmarkItem>(key)?.Value ?? -1;

    public override int List(ISpoObjectSpace space) =>
        space.Query<BenchmarkItem>().Where(x => x.Value >= 100 && x.Value < 200).ToList().Count;

    public override int ReadOnlyList(ISpoObjectSpace space) =>
        space.Query<BenchmarkItem>().Where(x => x.Value >= 100 && x.Value < 200).ReadOnly().ToList().Count;

    public override (int Count, int First) Page(ISpoObjectSpace space)
    {
        var rows = space.Query<BenchmarkItem>().Where(x => x.Value >= LobEnvironment.SecuredFloor).OrderBy(x => x.Value)
            .Skip(LobEnvironment.PageSkip).Take(LobEnvironment.PageSize).ToList();
        return (rows.Count, rows.Count > 0 ? rows[0].Value : -1);
    }

    public override (int Owners, int Children) Include(ISpoObjectSpace space)
    {
        var owners = space.Query<PlainOwner>().Include(o => o.Children).ToList();
        return (owners.Count, owners.Sum(o => o.Children.Count));
    }

    public override string DescriptionOf(ISpoObjectSpace space, Guid key) => space.GetObjectByKey<BenchmarkItem>(key)!.Description;

    public override int CountItems(ISpoObjectSpace space) => space.Query<BenchmarkItem>().Count();

    public override void CommitOne(ISpoObjectSpace space, Guid key, string description)
    {
        space.GetObjectByKey<BenchmarkItem>(key)!.Description = description;
        space.CommitChanges();
    }

    public override void CommitTen(ISpoObjectSpace space, int start)
    {
        for (var i = start; i < start + 10; i++)
        {
            var item = space.CreateObject<BenchmarkItem>();
            item.Name = ItemName(i);
            item.Description = ItemDescription(i);
            item.Value = i;
        }
        space.CommitChanges();
    }
}

internal sealed class CompanyOps : LobOps
{
    public override void SeedOwner(ISpoObjectSpace space, int index, Guid? company)
    {
        var owner = space.CreateObject<CompanyOwner>();
        owner.Name = $"Owner {index:D2}";
        space.SetCompanyOf(owner, company!.Value);
        for (var c = 0; c < LobEnvironment.ChildrenPerOwner; c++)
        {
            var child = space.CreateObject<CompanyChild>();
            child.Name = $"Child {index:D2}-{c:D2}";
            child.Value = c;
            child.Owner = owner;
            space.SetCompanyOf(child, company.Value);
        }
    }

    public override int GetByKey(ISpoObjectSpace space, Guid key) => space.GetObjectByKey<CompanyItem>(key)?.Value ?? -1;

    public override int List(ISpoObjectSpace space) =>
        space.Query<CompanyItem>().Where(x => x.Value >= 100 && x.Value < 200).ToList().Count;

    public override int ReadOnlyList(ISpoObjectSpace space) =>
        space.Query<CompanyItem>().Where(x => x.Value >= 100 && x.Value < 200).ReadOnly().ToList().Count;

    public override (int Count, int First) Page(ISpoObjectSpace space)
    {
        var rows = space.Query<CompanyItem>().Where(x => x.Value >= LobEnvironment.SecuredFloor).OrderBy(x => x.Value)
            .Skip(LobEnvironment.PageSkip).Take(LobEnvironment.PageSize).ToList();
        return (rows.Count, rows.Count > 0 ? rows[0].Value : -1);
    }

    public override (int Owners, int Children) Include(ISpoObjectSpace space)
    {
        var owners = space.Query<CompanyOwner>().Include(o => o.Children).ToList();
        return (owners.Count, owners.Sum(o => o.Children.Count));
    }

    public override string DescriptionOf(ISpoObjectSpace space, Guid key) => space.GetObjectByKey<CompanyItem>(key)!.Description;

    public override int CountItems(ISpoObjectSpace space) => space.Query<CompanyItem>().Count();

    public override void CommitOne(ISpoObjectSpace space, Guid key, string description)
    {
        space.GetObjectByKey<CompanyItem>(key)!.Description = description;
        space.CommitChanges();
    }

    public override void CommitTen(ISpoObjectSpace space, int start)
    {
        for (var i = start; i < start + 10; i++)
        {
            var item = space.CreateObject<CompanyItem>();
            item.Name = ItemName(i);
            item.Description = ItemDescription(i);
            item.Value = i;
        }
        space.CommitChanges();
    }
}

internal sealed class SecuredOps : LobOps
{
    public override void SeedOwner(ISpoObjectSpace space, int index, Guid? company)
    {
        var owner = space.CreateObject<SecuredOwner>();
        owner.Name = $"Owner {index:D2}";
        for (var c = 0; c < LobEnvironment.ChildrenPerOwner; c++)
        {
            var child = space.CreateObject<SecuredChild>();
            child.Name = $"Child {index:D2}-{c:D2}";
            child.Value = c;
            child.Owner = owner;
        }
    }

    public override int GetByKey(ISpoObjectSpace space, Guid key) => space.GetObjectByKey<SecuredItem>(key)?.Value ?? -1;

    public override int List(ISpoObjectSpace space) =>
        space.Query<SecuredItem>().Where(x => x.Value >= 100 && x.Value < 200).ToList().Count;

    public override int ReadOnlyList(ISpoObjectSpace space) =>
        space.Query<SecuredItem>().Where(x => x.Value >= 100 && x.Value < 200).ReadOnly().ToList().Count;

    public override (int Count, int First) Page(ISpoObjectSpace space)
    {
        var rows = space.Query<SecuredItem>().Where(x => x.Value >= LobEnvironment.SecuredFloor).OrderBy(x => x.Value)
            .Skip(LobEnvironment.PageSkip).Take(LobEnvironment.PageSize).ToList();
        return (rows.Count, rows.Count > 0 ? rows[0].Value : -1);
    }

    public override (int Owners, int Children) Include(ISpoObjectSpace space)
    {
        var owners = space.Query<SecuredOwner>().Include(o => o.Children).ToList();
        return (owners.Count, owners.Sum(o => o.Children.Count));
    }

    public override string DescriptionOf(ISpoObjectSpace space, Guid key) => space.GetObjectByKey<SecuredItem>(key)!.Description;

    public override int CountItems(ISpoObjectSpace space) => space.Query<SecuredItem>().Count();

    public override void CommitOne(ISpoObjectSpace space, Guid key, string description)
    {
        space.GetObjectByKey<SecuredItem>(key)!.Description = description;
        space.CommitChanges();
    }

    public override void CommitTen(ISpoObjectSpace space, int start)
    {
        for (var i = start; i < start + 10; i++)
        {
            var item = space.CreateObject<SecuredItem>();
            item.Name = ItemName(i);
            item.Description = ItemDescription(i);
            item.Value = i;
        }
        space.CommitChanges();
    }
}
