using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Frelis.SPO.Benchmarks;

public sealed class LobEfItem
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int Value { get; set; }
}

public sealed class LobEfOwner
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public string Name { get; set; } = "";
    public List<LobEfChild> Children { get; set; } = [];
}

public sealed class LobEfChild
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public string Name { get; set; } = "";
    public int Value { get; set; }
    public Guid? OwnerId { get; set; }
    public LobEfOwner? Owner { get; set; }
}

/// <summary>
/// The EF Core mirror of one mode of the line-of-business scenarios (card P1.F6.1): the same tables and columns, and the mode's restriction as
/// a global query filter, with the tenant or the company as a shadow property. Plain, company and secured are three context types so that EF
/// Core builds and caches one model each.
/// </summary>
public abstract class LobEfContext(DbContextOptions options, LobMode mode) : DbContext(options)
{
    private static readonly ValueConverter<DateTime, long> TicksConverter = new(v => v.Ticks, v => new DateTime(v, DateTimeKind.Utc));
    private static readonly ValueConverter<Guid, string> GuidText = new(v => v.ToString("D"), v => Guid.Parse(v));
    private static readonly ValueConverter<Guid?, string?> NullableGuidText = new(v => v == null ? null : v.Value.ToString("D"), v => v == null ? null : Guid.Parse(v));

    // Read by the query filters, so EF Core sends them as parameters of the statement and not as constants of the model.
    private Guid tenantId = LobEnvironment.Tenant;
    private List<Guid> activeCompanies = [.. LobEnvironment.Companies];

    public DbSet<LobEfItem> Items => Set<LobEfItem>();

    public DbSet<LobEfOwner> Owners => Set<LobEfOwner>();

    public DbSet<LobEfChild> Children => Set<LobEfChild>();

    /// <summary>The name of the shadow property that holds the scope (<c>TenantId</c> or <c>CompanyId</c>); null in plain mode.</summary>
    public string? ScopeProperty => mode switch { LobMode.Company => "CompanyId", LobMode.Secured => "TenantId", _ => null };

    /// <summary>Stamps the scope on a new row, as FrankenSPO does: the first active company, or the tenant.</summary>
    public void Stamp(object entity)
    {
        if (ScopeProperty is { } name)
            Entry(entity).Property(name).CurrentValue = mode == LobMode.Company ? LobEnvironment.Companies[0] : LobEnvironment.Tenant;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var (items, owners, children) = mode switch
        {
            LobMode.Plain => ("benchmark_items", "plain_owners", "plain_children"),
            LobMode.Company => ("company_items", "company_owners", "company_children"),
            _ => ("secured_items", "secured_owners", "secured_children"),
        };

        modelBuilder.Entity<LobEfItem>(e => Common(e, items));
        modelBuilder.Entity<LobEfOwner>(e => Common(e, owners));
        modelBuilder.Entity<LobEfChild>(e =>
        {
            Common(e, children);
            e.Property(x => x.OwnerId).HasColumnName("Owner").HasConversion(NullableGuidText);
            e.HasOne(x => x.Owner).WithMany(x => x.Children).HasForeignKey(x => x.OwnerId);
        });

        switch (mode)
        {
            case LobMode.Company:
                modelBuilder.Entity<LobEfItem>().HasQueryFilter(x => activeCompanies.Contains(EF.Property<Guid>(x, "CompanyId")));
                modelBuilder.Entity<LobEfOwner>().HasQueryFilter(x => activeCompanies.Contains(EF.Property<Guid>(x, "CompanyId")));
                modelBuilder.Entity<LobEfChild>().HasQueryFilter(x => activeCompanies.Contains(EF.Property<Guid>(x, "CompanyId")));
                break;
            case LobMode.Secured:
                modelBuilder.Entity<LobEfItem>().HasQueryFilter(x => EF.Property<Guid>(x, "TenantId") == tenantId && x.Value >= LobEnvironment.SecuredFloor);
                modelBuilder.Entity<LobEfOwner>().HasQueryFilter(x => EF.Property<Guid>(x, "TenantId") == tenantId);
                modelBuilder.Entity<LobEfChild>().HasQueryFilter(x => EF.Property<Guid>(x, "TenantId") == tenantId && x.Value >= 0);
                break;
        }
    }

    private void Common<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> entity, string table) where T : class
    {
        entity.ToTable(table);
        entity.HasKey("Id");
        entity.Property<Guid>("Id").HasColumnName("Id").HasConversion(GuidText);
        entity.Property<DateTime>("CreatedAt").HasColumnName("CreatedAt").HasConversion(TicksConverter);
        entity.Property<DateTime>("ModifiedAt").HasColumnName("ModifiedAt").HasConversion(TicksConverter);
        entity.Property<string?>("CreatedBy").HasColumnName("CreatedBy");
        entity.Property<string?>("ModifiedBy").HasColumnName("ModifiedBy");
        if (ScopeProperty is { } scope)
            entity.Property<Guid>(scope).HasColumnName(scope).HasConversion(GuidText);
    }
}

public sealed class PlainLobEfContext(DbContextOptions<PlainLobEfContext> options) : LobEfContext(options, LobMode.Plain);

public sealed class CompanyLobEfContext(DbContextOptions<CompanyLobEfContext> options) : LobEfContext(options, LobMode.Company);

public sealed class SecuredLobEfContext(DbContextOptions<SecuredLobEfContext> options) : LobEfContext(options, LobMode.Secured);
