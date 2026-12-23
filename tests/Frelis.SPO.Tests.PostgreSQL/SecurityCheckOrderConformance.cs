using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The right to change security data is asked before any check on stored data, on PostgreSQL.
public sealed class SecurityCheckOrderTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityCheckOrderTests(fixture), IClassFixture<PostgreSqlFixture>;
