using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Tests.Conformance;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>
/// A connection that cannot be opened (card P1.F23.5c): <c>SPO1260</c> on a direct open, and inside <c>SPO1132</c> through a data layer, with
/// the driver's exception inside and nothing of its text or the connection string in a message. No server needed.
/// </summary>
public sealed class SqlServerOpenFailureDialectTests
{
    private const string Marker = "MARKER5C23";

    private static string To(int port) =>
        $"Server=tcp:127.0.0.1,{port};Database=spo;User Id=spo;Password={Marker};Connect Timeout=2;ConnectRetryCount=0;Encrypt=false";

    private static SpoModelDefinition Definition() => new SpoModelBuilder().AddModule<IncludeModule>().Define();

    private static void AssertTransient(Exception? error)
    {
        if (error is SqlException unmapped)
        {
            var numbers = string.Join(", ", unmapped.Errors.Cast<SqlError>().Select(e => $"{e.Number}/{e.Class}"));
            var nativeCode = (unmapped.InnerException as Win32Exception)?.NativeErrorCode;
            var causes = new List<string>();
            for (var cause = unmapped.InnerException; cause is not null; cause = cause.InnerException)
                causes.Add(cause is SocketException socket ? $"{nameof(SocketException)} {socket.SocketErrorCode}" : cause.GetType().Name);
            var states = string.Join(", ", unmapped.Errors.Cast<SqlError>().Select(e => e.State));
            Assert.Fail($"Unmapped SqlClient open error. Number/class: {numbers}. State: {states}. Native code: {nativeCode}. Causes: {string.Join(" > ", causes)}. Driver: {unmapped.Message}");
        }
        var transient = Assert.IsType<SpoTransientException>(error);
        Assert.Equal(("SPO1260", SpoTransientPhase.BeforeSend), (transient.Code, transient.Phase));
        var driver = Assert.IsType<SqlException>(transient.InnerException);
        Assert.DoesNotContain(driver.Message, transient.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, transient.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", transient.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedConnectionOpenedDirectlyIsTheTransientError()
    {
        // Nothing listens on port 1 of the loopback.
        ISpoProvider provider = new SqlServerProvider(To(1));
        var model = Definition().Bind(provider);

        AssertTransient(Record.Exception(() => model.OpenObjectSpace().Query<IncRegion>().ToList()));
        AssertTransient(await Record.ExceptionAsync(async () => await provider.OpenAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task TheAvailabilityProbeSeesARefusedConnectionAsUnreachable()
    {
        Frelis.SPO.Core.Data.ISpoAvailabilityProbe probe = new SqlServerProvider(To(1));

        var error = await Assert.ThrowsAsync<SqlException>(() => probe.ProbeAsync(CancellationToken.None));

        Assert.True(probe.IsUnreachable(error));
    }

    [Fact]
    public void ALoginThatTimesOutIsTheTransientError()
    {
        // A listener that never answers the login.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        ISpoProvider provider = new SqlServerProvider(To(((IPEndPoint)silent.LocalEndpoint).Port));

        AssertTransient(Record.Exception(() => provider.Open()));
    }

    [Fact]
    public async Task ThroughADataLayerTheTransientErrorIsInsideTheOpenFailure()
    {
        await using var factory = SpoDataLayers.Create(d => d.Default(Definition(), new SqlServerProvider(To(1))));

        var sync = Assert.Throws<SpoModelException>(() => factory.Activate());
        await using var space = factory.CreateObjectSpace();
        var async = await Assert.ThrowsAsync<SpoModelException>(() => space.Query<IncRegion>().ToListAsync());

        foreach (var error in new[] { sync, async })
        {
            Assert.Equal(SpoModelException.DataLayerOpenFailed, error.Code);
            Assert.Contains(nameof(SqlException), error.Message, StringComparison.Ordinal);
            AssertTransient(error.InnerException);
        }
    }

    [Theory]
    [InlineData(18456)] // login failed
    [InlineData(4060)] // the database cannot be opened
    [InlineData(229)] // permission denied
    public void ARefusalTheApplicationHasToCorrectStaysTheDriversError(int number) =>
        Assert.Null(SqlServerErrorMap.MapOpenError(SqlServerTestErrors.Create(number)));

    [Theory]
    [InlineData(1225)] // connection refused
    [InlineData(258)] // the transport timed out before the connection opened
    public void ANativeTransportFailureIsTransientOnlyAtOpen(int number)
    {
        var nativeFailure = SqlServerTestErrors.Create(number, severity: 20);
        AssertTransient(SqlServerErrorMap.MapOpenError(nativeFailure));
        Assert.Null(SqlServerErrorMap.MapTransientError(nativeFailure));

        var engineError = SqlServerTestErrors.Create(number, severity: 16);
        Assert.Null(SqlServerErrorMap.MapOpenError(engineError));
        Assert.Null(SqlServerErrorMap.MapTransientError(engineError));
    }

    [Theory]
    [InlineData(1225)]
    [InlineData(258)]
    public void AZeroNumberCanCarryTheNativeTransportFailureAsItsCause(int number)
    {
        var nativeFailure = new Win32Exception(number);
        var mapped = SqlServerErrorMap.MapOpenError([0], 20, nativeFailure, nativeFailure);

        Assert.Equal(SpoTransientPhase.BeforeSend, Assert.IsType<SpoTransientException>(mapped).Phase);
        Assert.Null(SqlServerErrorMap.MapOpenError([0], 20, new Win32Exception(5), nativeFailure));
    }

    // What the driver reports on macOS: number 0 and no socket error.
    [Theory]
    [InlineData("(provider: TCP Provider, error: 40 - Could not open a connection to SQL Server)", true)]
    [InlineData("(Anbieter: TCP Provider, Fehler: 40 - Verbindung konnte nicht geöffnet werden)", true)]
    [InlineData("(provider: TCP Provider, error: 35 - An internal exception was caught)", false)]
    [InlineData("(provider: TCP Provider, error: 35 - step 40 - failed)", false)]
    [InlineData("(provider: SSL Provider, error: 40 - The certificate chain was issued by an authority that is not trusted)", false)]
    [InlineData("", false)]
    public void AZeroNumberWithoutACauseIsTransientOnlyWhenNoConnectionWasOpened(string details, bool transient)
    {
        var error = new InvalidOperationException("A network-related or instance-specific error occurred. " + details);

        Assert.Equal(transient, SqlServerErrorMap.MapOpenError([0], 20, null, error) is { Phase: SpoTransientPhase.BeforeSend });
        Assert.Null(SqlServerErrorMap.MapOpenError([0], 20, new System.Security.Authentication.AuthenticationException(), error));
        Assert.Null(SqlServerErrorMap.MapOpenError([0], 16, null, error));
        Assert.Null(SqlServerErrorMap.MapOpenError([18456], 20, null, error));
        Assert.NotNull(SqlServerErrorMap.MapOpenError([0], 20, new TimeoutException(), error));
    }

    [Fact]
    public void AFailedLoginIsNotTransientEvenBesideARetryableNumber()
    {
        var inner = new InvalidOperationException("x");

        Assert.Null(SqlServerErrorMap.MapOpenError([4060, 40613], 20, null, inner));
        Assert.Null(SqlServerErrorMap.MapOpenError([0], 20, null, inner)); // a fatal error with no cause: a handshake or a certificate
        Assert.NotNull(SqlServerErrorMap.MapOpenError([0], 20, new SocketException(), inner));
        Assert.NotNull(SqlServerErrorMap.MapOpenError([-2], 11, null, inner));
    }
}
