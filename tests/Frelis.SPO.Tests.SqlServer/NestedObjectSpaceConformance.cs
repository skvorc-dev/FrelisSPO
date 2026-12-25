using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

// Cards P1.F5b.1 to P1.F5b.3: the nested ObjectSpace on this provider.

public sealed class NestedCommitTests(SqlServerFixture fixture) : Conformance.NestedCommitTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NestedCollectionHandlerTests(SqlServerFixture fixture) : Conformance.NestedCollectionHandlerTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NestedLifecycleTests(SqlServerFixture fixture) : Conformance.NestedLifecycleTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NestedObjectSpaceTests(SqlServerFixture fixture) : Conformance.NestedObjectSpaceTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NestedWiringTests(SqlServerFixture fixture) : Conformance.NestedWiringTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NonPersistentObjectTests(SqlServerFixture fixture) : Conformance.NonPersistentObjectTests(fixture), IClassFixture<SqlServerFixture>;
public sealed class NonPersistentSpaceTests(SqlServerFixture fixture) : Conformance.NonPersistentSpaceTests(fixture), IClassFixture<SqlServerFixture>;

public sealed class ObjectSpaceModelTests(SqlServerFixture fixture) : Conformance.ObjectSpaceModelTests(fixture), IClassFixture<SqlServerFixture>;
