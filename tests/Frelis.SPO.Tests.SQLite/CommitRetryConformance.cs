using System.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SQLite;
using Frelis.SPO.Provider.SQLite.Data;
using Frelis.SPO.Tests.Conformance;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The retry of a whole commit on SQLite (card P1.F23.6): SQLITE_IOERR is the lost connection; SQLite has no error that says "never sent".
public sealed class CommitRetryTests(SqliteFixture fixture) : Conformance.CommitRetryTests(fixture), IClassFixture<SqliteFixture>
{
    protected override Exception LostConnection() => new SqliteException("disk I/O error " + Marker, 10);

    [ConformanceTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void StandaloneCommitUncertaintyHonorsConnectionOwnership(bool callerOwned, bool childBorrows)
    {
        var provider = (SqliteProvider)Db.CreateProvider();
        using var model = new SpoModelBuilder().AddModule<CommitRetryModule>().Build(provider);
        using (var seed = model.OpenObjectSpace(Db.ConnectionString))
        {
            seed.CreateObject<CrNote>().Name = "initial";
            seed.CommitChanges();
        }

        using var supplied = new SqliteConnection(Db.ConnectionString);
        if (callerOwned)
            supplied.Open();
        var fault = LostConnection();
        provider.CommitHooks = new SqliteCommitHooks { AfterCommit = () => throw fault };
        using (var space = callerOwned ? model.OpenObjectSpace(supplied) : model.OpenObjectSpace(Db.ConnectionString))
        {
            using var child = childBorrows ? space.CreateNestedObjectSpace() : null;
            if (child is not null)
                Assert.Equal("initial", Assert.Single(child.Query<CrNote>()).Name);

            var error = Assert.Throws<SpoCommitUncertainException>(() =>
                space.Query<CrNote>().ExecuteUpdate(set => set.Set(note => note.Name, "changed")));
            Assert.Same(fault, error.InnerException);
            provider.CommitHooks = null;

            if (callerOwned || childBorrows)
            {
                Assert.Equal(SpoObjectSpaceException.Discarded, Assert.Throws<SpoObjectSpaceException>(() => space.Query<CrNote>().ToList()).Code);
                if (child is not null)
                    Assert.Equal(SpoObjectSpaceException.Discarded, Assert.Throws<SpoObjectSpaceException>(() => child.Query<CrNote>().ToList()).Code);
            }
            else
            {
                Assert.Equal("changed", Assert.Single(space.Query<CrNote>()).Name);
                Assert.Equal(1, space.Query<CrNote>().ExecuteUpdate(set => set.Set(note => note.Name, "again")));
            }
        }

        if (callerOwned)
            Assert.Equal(ConnectionState.Open, supplied.State);
    }
}
