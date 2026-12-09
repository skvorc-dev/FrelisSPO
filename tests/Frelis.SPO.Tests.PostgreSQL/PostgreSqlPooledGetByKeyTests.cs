using Frelis.SPO.Core.Model;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Tests.Conformance;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class PostgreSqlPooledGetByKeyTests(PostgreSqlFixture fixture) : ConformanceTests(fixture), IClassFixture<PostgreSqlFixture>
{
    [ConformanceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReopeningAnObjectSpaceResetsTheSessionAndReusesThePreparedKeyedSelect(bool applicationOwnsPool)
    {
        var database = (PostgreSqlDatabase)Db;
        var settings = new NpgsqlConnectionStringBuilder(database.SchemaConnectionString)
        {
            ApplicationName = "spo-prepared-get-by-key",
            MaxPoolSize = 1,
            Pooling = true,
            NoResetOnClose = false,
        };
        settings.Remove("Max Auto Prepare");
        settings.Remove("Auto Prepare Min Usages");

        using var supplied = applicationOwnsPool
            ? NpgsqlDataSource.Create(settings.ConnectionString + ";Max Auto Prepare=50;Auto Prepare Min Usages=2")
            : null;
        var definition = new SpoModelBuilder().AddModule<ShipmentModule>().Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, options =>
        {
            if (supplied is null)
                options.UsePostgreSql(settings.ConnectionString);
            else
                options.UsePostgreSql(supplied);
        }));
        var provider = (PostgreSqlProvider)((SpoObjectSpaceFactory)factory).Layer(null).Provider;
        var cancellation = CancellationToken.None;

        Guid key;
        await using (var seed = factory.CreateObjectSpace())
        {
            var shipment = seed.CreateObject<Shipment>();
            shipment.Code = "prepared-key";
            key = shipment.Id;
            await seed.CommitChangesAsync(cancellation);
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var space = factory.CreateObjectSpace();
            Assert.Equal("prepared-key", space.GetObjectByKey<Shipment>(key)?.Code);
        }

        (string Name, DateTime PreparedAt, long Executions) prepared;
        await using (var first = await provider.DataSource.OpenConnectionAsync(cancellation))
        {
            prepared = await PreparedKeyedSelect(first, cancellation);
            await using var marker = new NpgsqlCommand("SET application_name = 'spo-reset-marker'", first);
            await marker.ExecuteNonQueryAsync(cancellation);
        }

        await using (var space = factory.CreateObjectSpace())
        {
            Assert.Equal("prepared-key", (await space.GetObjectByKeyAsync<Shipment>(key, cancellation))?.Code);
        }

        await using var reopened = await provider.DataSource.OpenConnectionAsync(cancellation);
        Assert.Equal((prepared.Name, prepared.PreparedAt, prepared.Executions + 1), await PreparedKeyedSelect(reopened, cancellation));
        await using var name = new NpgsqlCommand("SELECT current_setting('application_name')", reopened);
        Assert.Equal(settings.ApplicationName, await name.ExecuteScalarAsync(cancellation));
    }

    private static async Task<(string Name, DateTime PreparedAt, long Executions)> PreparedKeyedSelect(NpgsqlConnection connection, CancellationToken cancellation)
    {
        // Both pools auto-prepare this probe on its second use. Bind the pattern so the probe's SQL cannot match itself.
        await using var command = new NpgsqlCommand("""
            SELECT name, prepare_time, generic_plans + custom_plans FROM pg_prepared_statements
            WHERE statement LIKE @keyedSelect
              AND parameter_types = ARRAY['uuid'::regtype]
            """, connection);
        command.Parameters.AddWithValue("keyedSelect", """SELECT % FROM "Shipment"%$1%""");
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        Assert.True(await reader.ReadAsync(cancellation), "The pooled connection has no prepared Shipment key query.");
        var prepared = (reader.GetString(0), reader.GetDateTime(1), reader.GetInt64(2));
        Assert.False(await reader.ReadAsync(cancellation));
        return prepared;
    }
}
