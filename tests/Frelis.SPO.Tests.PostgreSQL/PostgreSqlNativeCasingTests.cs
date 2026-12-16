using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlNativeCasingTests
{
    [ConformanceFact]
    public async Task BuiltInCasingUsesTheDatabasesCLocale()
    {
        var name = PostgreSqlDatabase.NewDatabaseName("scratch");
        var adminString = PostgreSqlServer.ConnectionString!;
        await using var admin = new NpgsqlConnection(adminString);
        await admin.OpenAsync();
        await using var create = admin.CreateCommand();
        create.CommandText = $"CREATE DATABASE \"{name}\" TEMPLATE template0 ENCODING 'UTF8' LOCALE_PROVIDER libc LC_COLLATE 'C' LC_CTYPE 'C'";
        await create.ExecuteNonQueryAsync();
        try
        {
            var database = new NpgsqlConnectionStringBuilder(adminString) { Database = name };
            await using var source = NpgsqlDataSource.Create(database.ConnectionString);
            using var model = new SpoModelBuilder().AddModule<SpoFilterEquivalenceModule>().Build(new PostgreSqlProvider(source));
            await using var space = model.OpenObjectSpace();

            const string text = "äÄ bB";
            var row = space.CreateObject<EqRow>();
            row.Note = text;
            await space.CommitChangesAsync();

            var query = space.Query<EqRow>();
            var result = Assert.Single(await query
                .Select(item => new { Upper = item.Note!.ToUpperInvariant(), Lower = item.Note!.ToLowerInvariant() })
                .ToListAsync());
            Assert.Equal(("äÄ BB", "äÄ bb"), (result.Upper, result.Lower));
            Assert.NotEqual(text.ToUpperInvariant(), result.Upper);
            Assert.NotEqual(text.ToLowerInvariant(), result.Lower);
        }
        finally
        {
            await using var drop = admin.CreateCommand();
            drop.CommandText = $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)";
            await drop.ExecuteNonQueryAsync();
        }
    }
}
