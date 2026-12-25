using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class SubjectMovedKeysTests(SqlServerFixture fixture) : Conformance.SubjectMovedKeysTests(fixture), IClassFixture<SqlServerFixture>;
