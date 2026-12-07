using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class AliasValueTests(SqliteFixture fixture) : Conformance.AliasValueTests(fixture), IClassFixture<SqliteFixture>;
