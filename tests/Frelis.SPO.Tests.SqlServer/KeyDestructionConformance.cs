using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Destroying a subject's key and a tenant's keys on SqlServer (card P1.F16.6).
public sealed class KeyDestructionTests(SqlServerFixture fixture) : Conformance.KeyDestructionTests(fixture), IClassFixture<SqlServerFixture>;
