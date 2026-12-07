using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// The security tables of UseSecurity on SQLite (card P1.F14.1).
public sealed class SecuritySchemaTests(SqliteFixture fixture) : global::Frelis.SPO.Tests.Security.SecuritySchemaTests(fixture), IClassFixture<SqliteFixture>;
