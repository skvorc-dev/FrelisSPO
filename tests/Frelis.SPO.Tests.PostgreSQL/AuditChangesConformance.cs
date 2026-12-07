using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Level Changes audit entries on PostgreSQL (card P1.F15.3).
public sealed class AuditChangesTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditChangesTests(fixture), IClassFixture<PostgreSqlFixture>;
