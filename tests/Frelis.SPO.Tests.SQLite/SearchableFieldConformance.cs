using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Searchable protected fields on SQLite (card P1.F16.5).
public sealed class SearchableFieldTests(SqliteFixture fixture) : Conformance.SearchableFieldTests(fixture), IClassFixture<SqliteFixture>;
