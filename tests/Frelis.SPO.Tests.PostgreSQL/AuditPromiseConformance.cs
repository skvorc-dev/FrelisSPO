using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Promises of the audit guide on PostgreSQL (card DOCS.PROOF).
public sealed class AuditPromiseTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditPromiseTests(fixture), IClassFixture<PostgreSqlFixture>;
