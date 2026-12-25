using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Promises of the audit guide on SqlServer (card DOCS.PROOF).
public sealed class AuditPromiseTests(SqlServerFixture fixture) : global::Frelis.SPO.Tests.Conformance.AuditPromiseTests(fixture), IClassFixture<SqlServerFixture>;
