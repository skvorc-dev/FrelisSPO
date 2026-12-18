using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Passkey ceremonies on PostgreSQL (card P1.F14.12).
public sealed class PasskeyTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.PasskeyTests(fixture), IClassFixture<PostgreSqlFixture>;
