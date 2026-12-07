using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Level Security audit entries on PostgreSQL (card P1.F15.5).
public sealed class AuditSecurityTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditSecurityTests(fixture), IClassFixture<PostgreSqlFixture>;
