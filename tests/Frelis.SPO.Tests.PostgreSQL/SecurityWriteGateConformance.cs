using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The security write gate, denial explanations and CanAsync checks on PostgreSQL (card P1.F14.7).
public sealed class SecurityWriteGateTests(PostgreSqlFixture fixture) : global::Frelis.SPO.Tests.Security.SecurityWriteGateTests(fixture), IClassFixture<PostgreSqlFixture>;
