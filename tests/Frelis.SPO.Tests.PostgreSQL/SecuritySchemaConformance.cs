using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security tables of UseSecurity on PostgreSQL (card P1.F14.1).
public sealed class SecuritySchemaTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecuritySchemaTests(fixture), IClassFixture<PostgreSqlFixture>;
