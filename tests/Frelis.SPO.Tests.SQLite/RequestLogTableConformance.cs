using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The middle tier's request log table spo_requests on SQLite (card P1.F26.12a): created, structure-checked, written, replayed and purged.
public sealed class RequestLogTableTests(SqliteFixture fixture) : Conformance.RequestLogTableTests(fixture), IClassFixture<SqliteFixture>;
