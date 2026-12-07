using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Frelis.SPO.Benchmarks;

public sealed class BenchmarkDbContext(DbContextOptions<BenchmarkDbContext> options) : DbContext(options)
{
    // FrankenSPO stores a DateTime as UTC ticks by default (SpoDateTimeFormat.Ticks); EF Core maps the same integer.
    private static readonly ValueConverter<DateTime, long> TicksConverter =
        new(v => v.Ticks, v => new DateTime(v, DateTimeKind.Utc));

    public DbSet<BenchmarkItem> Items => Set<BenchmarkItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BenchmarkItem>(entity =>
        {
            entity.ToTable("benchmark_items");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id)
                .HasColumnName("id")
                .HasConversion(v => v.ToString("D"), v => Guid.Parse(v));
            // The table has no soft-delete or version columns (SpoSoftDelete(false), SpoVersioning(false)); DeletedBy exists only with soft delete.
            entity.Ignore(e => e.IsDeleted);
            entity.Ignore(e => e.DeletedAt);
            entity.Ignore(e => e.DeletedBy);
            entity.Ignore(e => e.Version);
            // The Guid actor ids are columns only in a model with built-in security (D-88).
            entity.Ignore(e => e.CreatedById);
            entity.Ignore(e => e.ModifiedById);
            entity.Ignore(e => e.DeletedById);
            // The Own* members are code-only setters for the protected system fields (D-125), not columns.
            entity.Ignore(e => e.OwnId);
            entity.Ignore(e => e.OwnCreatedAt);
            entity.Ignore(e => e.OwnModifiedAt);
            entity.Property(e => e.CreatedAt).HasColumnName("CreatedAt").HasConversion(TicksConverter);
            entity.Property(e => e.ModifiedAt).HasColumnName("ModifiedAt").HasConversion(TicksConverter);
            entity.Property(e => e.Name).HasColumnName("name");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.Value).HasColumnName("value");
        });
    }
}
