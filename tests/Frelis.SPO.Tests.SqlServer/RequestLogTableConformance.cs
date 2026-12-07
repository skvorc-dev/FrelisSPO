using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// The middle tier's request log table spo_requests on SqlServer (card P1.F26.12a): created, structure-checked, written, replayed and purged.
public sealed class RequestLogTableTests(SqlServerFixture fixture) : Conformance.RequestLogTableTests(fixture), IClassFixture<SqlServerFixture>;
