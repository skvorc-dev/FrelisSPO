using Microsoft.EntityFrameworkCore;

namespace Frelis.SPO.Benchmarks;

/// <summary>The EF Core side of the line-of-business scenarios on SQLite: a new context per call, the mode's global query filter (card P1.F6.1).</summary>
internal sealed class LobEf
{
    private readonly LobMode mode;
    private readonly DbContextOptions options;

    public LobEf(string connectionString, LobMode mode)
    {
        this.mode = mode;
        options = mode switch
        {
            LobMode.Plain => new DbContextOptionsBuilder<PlainLobEfContext>().UseSqlite(connectionString).Options,
            LobMode.Company => new DbContextOptionsBuilder<CompanyLobEfContext>().UseSqlite(connectionString).Options,
            _ => new DbContextOptionsBuilder<SecuredLobEfContext>().UseSqlite(connectionString).Options,
        };
    }

    public LobEfContext Context() => mode switch
    {
        LobMode.Plain => new PlainLobEfContext((DbContextOptions<PlainLobEfContext>)options),
        LobMode.Company => new CompanyLobEfContext((DbContextOptions<CompanyLobEfContext>)options),
        _ => new SecuredLobEfContext((DbContextOptions<SecuredLobEfContext>)options),
    };

    public int GetByKey(Guid key)
    {
        using var context = Context();
        return context.Items.AsNoTracking().FirstOrDefault(x => x.Id == key)?.Value ?? -1;
    }

    public int List()
    {
        using var context = Context();
        return context.Items.Where(x => x.Value >= 100 && x.Value < 200).ToList().Count;
    }

    public int ReadOnlyList()
    {
        using var context = Context();
        return context.Items.AsNoTracking().Where(x => x.Value >= 100 && x.Value < 200).ToList().Count;
    }

    public (int Count, int First) Page()
    {
        using var context = Context();
        var rows = context.Items.Where(x => x.Value >= LobEnvironment.SecuredFloor).OrderBy(x => x.Value)
            .Skip(LobEnvironment.PageSkip).Take(LobEnvironment.PageSize).ToList();
        return (rows.Count, rows.Count > 0 ? rows[0].Value : -1);
    }

    public (int Owners, int Children) Include()
    {
        using var context = Context();
        var owners = context.Owners.Include(o => o.Children).ToList();
        return (owners.Count, owners.Sum(o => o.Children.Count));
    }

    public void CommitOne(Guid key, string description)
    {
        using var context = Context();
        var item = context.Items.First(x => x.Id == key);
        item.Description = description;
        item.ModifiedAt = DateTime.UtcNow;
        context.SaveChanges();
    }

    public void CommitTen(int start)
    {
        using var context = Context();
        var now = DateTime.UtcNow;
        for (var i = start; i < start + 10; i++)
        {
            var item = new LobEfItem
            {
                Id = Guid.CreateVersion7(),
                CreatedAt = now,
                ModifiedAt = now,
                Name = $"Item {i:D4}",
                Description = $"Description for benchmark item {i:D4}",
                Value = i,
            };
            context.Items.Add(item);
            context.Stamp(item);
        }
        context.SaveChanges();
    }
}
