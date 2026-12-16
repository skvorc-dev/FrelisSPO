using Npgsql;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>A text longer than its column is SPO1261 against a real PostgreSQL server, as on SQL Server (card P1.PGVALERR).</summary>
public sealed class PostgreSqlValueErrorTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    [ConformanceFact]
    public void TruncationInASingleWriteABatchAndABulkUpdateMapsToSpo1261WithoutTheValue()
    {
        const string secret = "secret-value-exceeding-ten";
        var definition = new SpoModelBuilder().AddModule<InnerCommitModule>().Define();
        var provider = NewProvider();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, provider, provider.HasConnectionSource ? null : Db.ConnectionString, o => o.BatchSize = 100));
        factory.Activate();
        Db.Execute("ALTER TABLE \"Person\" ALTER COLUMN \"Name\" TYPE varchar(10)");

        static void AssertTooLong(SpoValueException error)
        {
            Assert.Equal(SpoValueException.ValueTooLongCode, error.Code);
            Assert.Equal("Person", error.Table);
            Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
            Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }

        using var space = factory.CreateObjectSpace();
        for (var i = 0; i < 10; i++)
            space.CreateObject<Person>().Name = "ok-" + i;
        space.CommitChanges();

        using (var single = factory.CreateObjectSpace())
        {
            single.CreateObject<Person>().Name = secret;
            AssertTooLong(Assert.Throws<SpoValueException>(single.CommitChanges));
        }

        // A batch of updates: the batch is rolled back to its savepoint and run again row by row.
        using (var batch = factory.CreateObjectSpace())
        {
            var people = batch.Query<Person>().ToList();
            for (var i = 0; i < people.Count; i++)
                people[i].Name = i == 4 ? secret : "u-" + i;
            AssertTooLong(Assert.Throws<SpoValueException>(batch.CommitChanges));
        }

        AssertTooLong(Assert.Throws<SpoValueException>(() => space.Query<Person>().ExecuteUpdate(s => s.Set(p => p.Name, secret))));

        Assert.All(Db.Rows("SELECT \"Name\" FROM \"Person\""), row => Assert.StartsWith("ok-", (string)row[0]!, StringComparison.Ordinal));
    }
}
