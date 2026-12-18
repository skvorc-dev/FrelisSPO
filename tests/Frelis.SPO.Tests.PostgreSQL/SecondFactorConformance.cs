using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Authenticator and recovery code on PostgreSQL (card P1.F14.11).
public sealed class SecondFactorTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecondFactorTests(fixture), IClassFixture<PostgreSqlFixture>;
