using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class SubjectExportTests(SqliteFixture fixture) : Conformance.SubjectExportTests(fixture), IClassFixture<SqliteFixture>;
