using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The middle tier's request log table spo_requests on PostgreSQL (card P1.F26.12a): created, structure-checked, written, replayed and purged.
public sealed class RequestLogTableTests(PostgreSqlFixture fixture) : Conformance.RequestLogTableTests(fixture), IClassFixture<PostgreSqlFixture>;
