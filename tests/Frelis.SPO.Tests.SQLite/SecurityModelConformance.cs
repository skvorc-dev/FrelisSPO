using Xunit;

namespace Frelis.SPO.Tests.SQLite;

// Generated security rules compared over every way in (card SECURITY.MODEL).
public sealed class SecurityModelTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.Remote.SecurityModelTests(fixture), IClassFixture<SqliteFixture>;

public sealed class UngrantedReferenceTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.Remote.UngrantedReferenceTests(fixture), IClassFixture<SqliteFixture>;

public sealed class RowRulePathTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.Remote.RowRulePathTests(fixture), IClassFixture<SqliteFixture>;

public sealed class RuleMeaningTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.Remote.RuleMeaningTests(fixture), IClassFixture<SqliteFixture>;

public sealed class ViewGrantTests(SqliteFixture fixture)
    : global::Frelis.SPO.Tests.Remote.ViewGrantTests(fixture), IClassFixture<SqliteFixture>;
