using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

public sealed class AssociationForeignKeyTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.Conformance.AssociationForeignKeyTests(fixture), IClassFixture<PostgreSqlFixture>;
