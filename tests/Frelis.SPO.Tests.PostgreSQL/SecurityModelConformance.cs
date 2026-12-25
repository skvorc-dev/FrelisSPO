using Xunit;

namespace Frelis.SPO.Tests.PostgreSQL;

// Generated security rules compared over every way in (card SECURITY.MODEL).
public sealed class SecurityModelTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.Remote.SecurityModelTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class UngrantedReferenceTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.Remote.UngrantedReferenceTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class RowRulePathTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.Remote.RowRulePathTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class RuleMeaningTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.Remote.RuleMeaningTests(fixture), IClassFixture<PostgreSqlFixture>;

public sealed class ViewGrantTests(PostgreSqlFixture fixture)
    : global::Frelis.SPO.Tests.Remote.ViewGrantTests(fixture), IClassFixture<PostgreSqlFixture>;
