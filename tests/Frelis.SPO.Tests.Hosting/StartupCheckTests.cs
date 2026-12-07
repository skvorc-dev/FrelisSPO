using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
