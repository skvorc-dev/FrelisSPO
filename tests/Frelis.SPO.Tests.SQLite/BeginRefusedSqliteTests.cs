using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>A BEGIN that SQLite itself refuses, because another connection holds the write lock.</summary>
public sealed class BeginRefusedSqliteTests(SqliteFixture fixture) : ConformanceTests(fixture), IClassFixture<SqliteFixture>
{
    [Fact]
    public void ABeginRefusedByTheWriteLockClosesTheConnectionAndTheRetryWrites()
    {
        var provider = NewProvider();
        var definition = new SpoModelBuilder().AddModule<GetByKeyCacheModule>().UseLockWait(TimeSpan.FromSeconds(1)).Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, Db.ConnectionString));
        using var space = factory.CreateObjectSpace();
        Assert.Null(space.GetObjectByKey<GcInt>(1));
        space.CreateObject<GcInt>(1).Name = "written";

        using (var holder = Db.OpenConnection(NewProvider()))
        {
            using var held = holder.BeginTransaction(); // BEGIN IMMEDIATE: the write lock
            Assert.ThrowsAny<SpoTransientLockException>(() => space.CommitChanges());
        }

        Assert.False(((SpoObjectSpace)space).IsOpened);
        space.CommitChanges();
        using var check = factory.CreateObjectSpace();
        Assert.Equal("written", check.GetObjectByKey<GcInt>(1)?.Name);
    }
}
