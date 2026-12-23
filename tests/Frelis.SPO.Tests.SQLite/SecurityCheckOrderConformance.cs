using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The right to change security data is asked before any check on stored data, on SQLite.
public sealed class SecurityCheckOrderTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityCheckOrderTests(fixture), IClassFixture<SqliteFixture>;
