using System.Diagnostics.Metrics;
using System.Globalization;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Provider.PostgreSQL;
using Xunit;
using Xunit.Abstractions;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class FactorySoakTests(PostgreSqlFixture fixture, ITestOutputHelper output)
    : global::Frelis.SPO.Tests.Security.FactorySoakTests(fixture, output), IClassFixture<PostgreSqlFixture>
{
    private readonly string application = $"spo-soak-{Guid.NewGuid():N}";

    protected override (ISpoProvider Provider, IDisposable? Lease) ExtendedProvider()
    {
        var database = (PostgreSqlDatabase)Db;
        var source = database.CreateDataSource(builder =>
        {
            builder.Name = application;
            builder.ConnectionStringBuilder.ApplicationName = application;
            builder.ConnectionStringBuilder.Pooling = true;
        });
        return (new PostgreSqlProvider(source), source);
    }

    protected override (int Open, int CheckedOut) SoakConnections(ISpoProvider provider)
    {
        int? idle = null;
        int? used = null;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, subscription) =>
            {
                if (instrument.Meter.Name == "Npgsql" && instrument.Name == "db.client.connection.count")
                    subscription.EnableMeasurementEvents(instrument);
            },
        };
        void Read(int count, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            string? pool = null;
            string? state = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "db.client.connection.pool.name")
                    pool = tag.Value as string;
                else if (tag.Key == "db.client.connection.state")
                    state = tag.Value as string;
            }

            if (pool != application)
                return;
            if (state == "idle")
                idle = count;
            else if (state == "used")
                used = count;
        }
        listener.SetMeasurementEventCallback<int>((_, count, tags, _) => Read(count, tags));
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) => Read(checked((int)count), tags));
        listener.Start();
        listener.RecordObservableInstruments();
        if (idle is not int idleCount || used is not int usedCount)
            throw new InvalidOperationException("The named Npgsql pool did not publish its idle and used connection counts.");
        return (idleCount + usedCount, usedCount);
    }

    protected override int OpenConnections(ISpoProvider provider)
    {
        using var probe = ((PostgreSqlDatabase)Db).OpenLegacyConnection();
        using var command = probe.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM pg_stat_activity WHERE datname = current_database() AND application_name = @application";
        command.Parameters.AddWithValue("application", application);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
