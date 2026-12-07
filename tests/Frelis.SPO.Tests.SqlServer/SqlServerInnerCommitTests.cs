using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// A failed commit inside a transaction block on a real SQL Server (D-86, card P1.F7.2a): when the transaction is still usable the
/// block goes on (the shared <c>InnerCommitTests</c>); when SQL Server has ended it, the block cannot commit and fails with the
/// error that ended it.
/// </summary>
public sealed class SqlServerInnerCommitTests(SqlServerFixture fixture) : ConformanceTests(fixture), IClassFixture<SqlServerFixture>
{
    private SpoModel? _model;

    private ISpoObjectSpace Open() => (_model ??= new SpoModelBuilder().AddModule<InnerCommitModule>().Build(NewProvider())).OpenObjectSpace(Db);

    private static Person NewPerson(ISpoObjectSpace space, string name, Guid? id = null)
    {
        var created = space.CreateObject<Person>(id ?? Guid.Empty);
        created.Name = name;
        created.Balance = 1m;
        created.Level = Tier.Basic;
        created.Joined = DateTimeOffset.UnixEpoch;
        return created;
    }

    private long Rows() => Convert.ToInt64(Db.Scalar("SELECT count(*) FROM \"Person\""), System.Globalization.CultureInfo.InvariantCulture);

    [ConformanceFact]
    public void ATransactionTheServerEndedFailsTheBlockWithTheErrorThatEndedIt()
    {
        var clash = Guid.CreateVersion7();
        using (var seed = Open())
        {
            NewPerson(seed, "existing", clash);
            seed.CommitChanges();
        }

        using var space = Open();
        var connection = (SqlServerSpoConnection)((SpoObjectSpace)space).RowConnection!; // Safe: the SQL Server connection has the typed row path.
        Person? before = null;
        SpoUniqueViolationException? inside = null;
        var reached = false;

        var atEnd = Assert.Throws<SpoUniqueViolationException>(() => space.ExecuteInTransaction(_ =>
        {
            before = NewPerson(space, "before");
            space.CommitChanges();

            // With XACT_ABORT on, any error ends the whole transaction on the server: no savepoint can be rolled back to.
            using (var abort = new SqlCommand("SET XACT_ABORT ON", connection.Connection, connection.CurrentInner))
                abort.ExecuteNonQuery();
            NewPerson(space, "duplicate", clash);
            inside = Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
            reached = true; // the block swallows the error and ends normally
        }));

        Assert.True(reached);
        Assert.Same(inside, atEnd); // the block did not commit, and says why
        Assert.Equal(1, Rows());
        // Nothing of the block is accepted: what it wrote is pending again.
        Assert.True(space.IsNewObject(before!));
        Assert.Equal(0, before!.Version);
    }

    [ConformanceFact]
    public void AConstraintErrorLeavesTheTransactionUsableAndTheBlockCommits()
    {
        var clash = Guid.CreateVersion7();
        using (var seed = Open())
        {
            NewPerson(seed, "existing", clash);
            seed.CommitChanges();
        }

        using var space = Open();
        space.ExecuteInTransaction(_ =>
        {
            NewPerson(space, "before");
            space.CommitChanges();
            var duplicate = NewPerson(space, "duplicate", clash);
            Assert.Throws<SpoUniqueViolationException>(space.CommitChanges);
            space.Delete(duplicate);
            NewPerson(space, "after");
            space.CommitChanges();
        });

        Assert.Equal(3, Rows());
    }
}
