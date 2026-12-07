using System.Net;
using System.Net.Sockets;
using Npgsql;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.PostgreSQL;
using Frelis.SPO.Provider.PostgreSQL.Sql;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

/// <summary>
/// A connection that cannot be opened (card P1.F23.5c): <c>SPO1260</c> on a direct open, and inside <c>SPO1132</c> through a data layer, with
/// the driver's exception inside and nothing of its text or the connection string in a message. No server needed.
/// </summary>
public sealed class PostgreSqlOpenFailureDialectTests
{
    private const string Marker = "MARKER5C24";

    private static NpgsqlDataSource To(int port) =>
        NpgsqlDataSource.Create($"Host=127.0.0.1;Port={port};Username=spo;Password={Marker};Timeout=2");

    private static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<IncludeModule>().Define();

    private static void AssertTransient(Exception? error)
    {
        var transient = Assert.IsType<SpoTransientException>(error);
        Assert.Equal(("SPO1260", SpoTransientPhase.BeforeSend), (transient.Code, transient.Phase));
        var driver = Assert.IsAssignableFrom<NpgsqlException>(transient.InnerException);
        Assert.DoesNotContain(driver.Message, transient.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, transient.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", transient.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedConnectionOpenedDirectlyIsTheTransientError()
    {
        // Nothing listens on port 1 of the loopback.
        await using var dataSource = To(1);
        ISpoProvider provider = new PostgreSqlProvider(dataSource);
        var model = Definition().Bind(provider);

        AssertTransient(Record.Exception(() => model.OpenObjectSpace().Query<IncRegion>().ToList()));
        AssertTransient(await Record.ExceptionAsync(async () => await provider.OpenAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task AConnectionThatTimesOutIsTheTransientError()
    {
        // A listener that never answers the startup message.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        await using var dataSource = To(((IPEndPoint)silent.LocalEndpoint).Port);
        ISpoProvider provider = new PostgreSqlProvider(dataSource);

        AssertTransient(Record.Exception(() => provider.Open()));
    }

    [Fact]
    public async Task ThroughADataLayerTheTransientErrorIsInsideTheOpenFailure()
    {
        await using var dataSource = To(1);
        await using var factory = SpoDataLayers.Create(d => d.Default(Definition(), new PostgreSqlProvider(dataSource)));

        var sync = Assert.Throws<SpoModelException>(() => factory.Activate());
        await using var space = factory.CreateObjectSpace();
        var async = await Assert.ThrowsAsync<SpoModelException>(() => space.Query<IncRegion>().ToListAsync());

        foreach (var error in new[] { sync, async })
        {
            Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
            Assert.Contains(nameof(NpgsqlException), error.Message, StringComparison.Ordinal);
            AssertTransient(error.InnerException);
        }
    }

    [Theory]
    [InlineData("28P01")] // a wrong password
    [InlineData("28000")] // a refused login
    [InlineData("3D000")] // a missing database
    [InlineData("42501")] // a missing right
    public void ARefusalTheApplicationHasToCorrectStaysTheDriversError(string sqlState) =>
        Assert.Null(PostgreSqlDialect.MapOpenError(new PostgresException("x", "FATAL", "FATAL", sqlState)));
}
