using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class LegacyAuditColumnTests(PostgreSqlFixture fixture) : Conformance.LegacyAuditColumnTests(fixture), IClassFixture<PostgreSqlFixture>;
