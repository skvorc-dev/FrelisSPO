using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// The company of unsaved objects in a child (#557).
public sealed class NestedCompanyTests(PostgreSqlFixture fixture) : Conformance.NestedCompanyTests(fixture), IClassFixture<PostgreSqlFixture>;
