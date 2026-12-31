using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Hosting;
using Xunit;

namespace Frelis.SPO.Tests.Hosting;

/// <summary>The startup check: every layer activates when the host starts, before every hosted service, and never migrates (card P1.F9.3b).</summary>
public sealed class StartupCheckTests
{
    /// <summary>Records the operation of every statement: the command log of these tests.</summary>
    private sealed class CommandLog : ISpoTrace
    {
        public ConcurrentQueue<SpoTraceOperation> Operations { get; } = new();

        public bool IsActive => true;

        public void CommandStart(SpoTraceCommand command) => Operations.Enqueue(command.Operation);

        public void FirstRow(SpoTraceCommand command)
        {
        }

        public void CommandFinish(SpoTraceCommand command)
        {
        }

        public void Error(SpoTraceEvent id, SpoTraceCommand? command, Type exception)
        {
        }

        public void Message(SpoTraceEvent id, string message)
        {
        }
    }

    /// <summary>A hosted service registered before AddSpo, which records whether the default layer was activated when it started.</summary>
    private sealed class Witness(ISpoObjectSpaceFactory factory) : IHostedService
    {
        public bool? SawActivated { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            SawActivated = ((SpoObjectSpaceFactory)factory).Layer(null).IsActivated;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static IHost Host(SpoModelDefinition definition, TempDatabase db, SpoSchemaMode mode, Action<IServiceCollection>? before = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        before?.Invoke(builder.Services);
        builder.Services.AddSpo(definition, o => (o.Database, o.ConnectionString, o.SchemaMode) = ("sqlite", db.ConnectionString, mode));
        return builder.Build();
    }

    private static int Tables(TempDatabase db)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table'";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Execute(TempDatabase db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartupWarnsOnceForIgnoredProviderKeysWithoutLoggingTheirValues(bool hasIgnoredSettings)
    {
        const string ignoredValue = "ignored-value-marker";
        using var main = new TempDatabase();
        using var archive = new TempDatabase();
        var logs = new LogCapture();
        var definition = HostingModel.Definition();
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.AddProvider(logs);
        builder.Services.AddSpo(definition, options => (options.Database, options.ConnectionString) = ("sqlite", main.ConnectionString));
        builder.Services.AddSpo("archive", definition, options =>
        {
            options.DataLayer.UseProvider("sqlite", SpoProviderSettings.FromConnectionString(archive.ConnectionString));
            if (hasIgnoredSettings)
            {
                options.ConnectionString = ignoredValue;
                options.ProviderOptions["BusyTimeout"] = ignoredValue;
            }
        });
        using var host = builder.Build();

        await host.StartAsync();
        var factory = host.Services.GetRequiredService<ISpoObjectSpaceFactory>();
        using var space = factory.CreateObjectSpace(dataLayer: "archive");
        Assert.Empty(space.Query<HsNote>().ToList());

        var warnings = logs.Lines.Where(line => line.Level == LogLevel.Warning).ToArray();
        if (hasIgnoredSettings)
        {
            var warning = Assert.Single(warnings);
            Assert.Contains("archive", warning.Text, StringComparison.Ordinal);
            Assert.Contains("ConnectionString", warning.Text, StringComparison.Ordinal);
            Assert.Contains("Options:BusyTimeout", warning.Text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(warnings);
        }

        Assert.DoesNotContain(logs.Lines, line => line.Text.Contains(ignoredValue, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWrongSchemaMakesStartThrowAndRunsNoDdl()
    {
        using var db = new TempDatabase();
        Execute(db, "CREATE TABLE \"HsNote\" (\"Id\" TEXT NOT NULL PRIMARY KEY)"); // no Text column
        var log = new CommandLog();
        var definition = new SpoModelBuilder().AddModule<HostingModule>().UseTrace(log).Define();
        using var host = Host(definition, db, SpoSchemaMode.CheckOnly);

        await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());

        Assert.DoesNotContain(SpoTraceOperation.Schema, log.Operations);
        Assert.Equal(1, Tables(db));
        Assert.False(((SpoObjectSpaceFactory)host.Services.GetRequiredService<ISpoObjectSpaceFactory>()).Layer(null).IsActivated);
    }

    [Fact]
    public async Task AnOldSchemaWithAPendingMigrationMakesStartThrowAndIsNotMigrated()
    {
        using var db = new TempDatabase();
        using (var factory = SpoDataLayers.Create(d => d.Default(HostingModel.Definition(), o => o.UseProvider("sqlite",
            Frelis.SPO.Abstractions.Providers.SpoProviderSettings.FromConnectionString(db.ConnectionString)))))
            factory.Migrate(); // stamped at the model without tags
        var before = Tables(db);
        var log = new CommandLog();
        var definition = new SpoModelBuilder().AddModule<HostingModule>().AddModule<HostingTagModule>().UseTrace(log).Define();
        using var host = Host(definition, db, SpoSchemaMode.RequireCurrent);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());

        Assert.IsAssignableFrom<SpoMigrationStateException>(error);
        Assert.DoesNotContain(SpoTraceOperation.Schema, log.Operations);
        Assert.Equal(before, Tables(db));
    }

    [Fact]
    public async Task WithACorrectSchemaAnotherHostedServiceStartsWithTheLayerActivated()
    {
        using var db = new TempDatabase();
        using var host = Host(HostingModel.Definition(), db, SpoSchemaMode.CreateOrCheck,
            s => s.AddSingleton<Witness>().AddHostedService(sp => sp.GetRequiredService<Witness>()));

        await host.StartAsync();
        try
        {
            Assert.True(host.Services.GetRequiredService<Witness>().SawActivated);
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
