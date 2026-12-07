using System.Net.Sockets;
using Npgsql;
using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The typed transient error on PostgreSQL (card P1.F23.5): an I/O error is the lost connection, a socket error the refused one.
public sealed class TransientErrorTests(PostgreSqlFixture fixture) : Conformance.TransientErrorTests(fixture), IClassFixture<PostgreSqlFixture>
{
    protected override Exception LostConnection() => new NpgsqlException("connection lost " + Marker, new IOException("reset " + Marker));

    protected override Exception? RefusedConnection() => new NpgsqlException("refused " + Marker, new SocketException((int)SocketError.ConnectionRefused));

    protected override Exception LockTimeout() => new PostgresException("canceling statement " + Marker, "ERROR", "ERROR", "55P03");
}
