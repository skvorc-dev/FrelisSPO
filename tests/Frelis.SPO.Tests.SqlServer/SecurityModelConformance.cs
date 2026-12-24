using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Generated security rules compared over every way in (card SECURITY.MODEL).
public sealed class SecurityModelTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.Remote.SecurityModelTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class UngrantedReferenceTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.Remote.UngrantedReferenceTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class RowRulePathTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.Remote.RowRulePathTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class RuleMeaningTests(SqlServerFixture fixture)
    : global::Frelis.SPO.Tests.Remote.RuleMeaningTests(fixture), IClassFixture<SqlServerFixture>;
