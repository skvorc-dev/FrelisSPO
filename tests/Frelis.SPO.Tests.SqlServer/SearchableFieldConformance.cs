using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Searchable protected fields on SQL Server (card P1.F16.5).
public sealed class SearchableFieldTests(SqlServerFixture fixture) : Conformance.SearchableFieldTests(fixture), IClassFixture<SqlServerFixture>;
