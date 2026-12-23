using Xunit;

namespace Frelis.SPO.Tests.SQLite;

public sealed class AssociationForeignKeyTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.Conformance.AssociationForeignKeyTests(fixture), IClassFixture<SqliteFixture>;
