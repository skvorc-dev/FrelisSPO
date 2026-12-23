using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

public sealed class AssociationForeignKeyTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.Conformance.AssociationForeignKeyTests(fixture), IClassFixture<SqlServerFixture>;
