using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Tests.Conformance;
using Frelis.SPO.Tests.SQLite.Remote;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>The remote fixture of card P1.F26.12a really goes over the wire: a client ObjectSpace, and the row lands in the real database.</summary>
public sealed class RemoteFixtureTests
{
    [Fact]
    public void TheSuitesObjectSpaceIsAClientsAndItsCommitReachesTheRealDatabase()
    {
        using var db = new SqliteRemoteFixture().CreateDatabase();
        var model = new SpoModelBuilder().AddModule<RqLogModule>().Build(db.CreateProvider());
        var id = Guid.CreateVersion7();
        using (var space = db.OpenObjectSpace(model))
        {
            Assert.True(((SpoObjectSpace)space).IsRemote);
            var item = space.CreateObject<RqLogItem>(id);
            item.Name = "over the wire";
            space.CommitChanges();
        }

        Assert.Equal("over the wire", db.Scalar($"SELECT \"Name\" FROM \"RqLogItem\" WHERE \"Id\" = {db.GuidLiteral(id)}"));
        Assert.Contains("spo_requests", db.TableNames()); // the served model's request log, written by the commit route
        Assert.Equal(1L, Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM \"spo_requests\""), System.Globalization.CultureInfo.InvariantCulture));
    }
}
