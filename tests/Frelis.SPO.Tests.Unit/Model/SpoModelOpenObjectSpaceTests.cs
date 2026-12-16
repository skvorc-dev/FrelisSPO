using System.Globalization;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

public sealed class SpoModelOpenObjectSpaceTests
{
    private static readonly Guid EntityIdVal = new("0195f0a2-0000-7000-8000-000000000001");

    private sealed class TestModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [new EntityMetadata(new EntityId(EntityIdVal), "App.Item", [new PropertyMetadata(1, "Name", typeof(string), false)])];
    }

    private sealed class FakeConnection : ISpoConnection
    {
        public bool EnsureSchemaCalled { get; private set; }
        public bool Disposed { get; private set; }
        public Exception? SchemaFailure { get; set; }

        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) => EnsureSchemaCalled = true;
        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken)
        {
            EnsureSchemaCalled = true;
            return SchemaFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }

        public ISpoTransaction BeginTransaction() => throw new NotImplementedException();
        public Task<ISpoTransaction> BeginTransactionAsync(CancellationToken cancellationToken) => throw new NotImplementedException();
        public IReadOnlyList<object?>? ReadRow(SchemaTable table, SpoKeyValue key) => throw new NotImplementedException();
        public Task<IReadOnlyList<object?>?> ReadRowAsync(SchemaTable table, SpoKeyValue key, CancellationToken cancellationToken) => throw new NotImplementedException();
        public IReadOnlyList<object?> Insert(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values) => throw new NotImplementedException();
        public Task<IReadOnlyList<object?>> InsertAsync(ISpoTransaction transaction, SchemaTable table, IReadOnlyList<object?> values, CancellationToken cancellationToken) => throw new NotImplementedException();
        public int Update(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion) => throw new NotImplementedException();
        public Task<int> UpdateAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, IReadOnlyList<SpoColumnValue> changes, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) => throw new NotImplementedException();
        public int Delete(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn = null, long? expectedVersion = null) => throw new NotImplementedException();
        public Task<int> DeleteAsync(ISpoTransaction transaction, SchemaTable table, SpoKeyValue key, string? versionColumn, long? expectedVersion, CancellationToken cancellationToken) => throw new NotImplementedException();
        public IReadOnlyList<IReadOnlyList<object?>> Query(SpoQuery query) => throw new NotImplementedException();
        public Task<IReadOnlyList<IReadOnlyList<object?>>> QueryAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotImplementedException();
        public long Count(SpoQuery query) => throw new NotImplementedException();
        public Task<long> CountAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotImplementedException();
        public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => throw new NotImplementedException();
        public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken) => throw new NotImplementedException();
        public bool Any(SpoQuery query) => throw new NotImplementedException();
        public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotImplementedException();
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeProvider : ISpoProvider
    {
        public FakeProvider(string name, bool hasConnectionSource)
        {
            Name = name;
            HasConnectionSource = hasConnectionSource;
        }

        public string Name { get; }
        public bool HasConnectionSource { get; }
        public IReadOnlySet<SpoCapability> Capabilities { get; init; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;

        public FakeConnection LastConnection { get; } = new();

        public ISpoConnection Open()
        {
            if (!HasConnectionSource)
                throw new InvalidOperationException("Requires connection string");
            return LastConnection;
        }

        public ISpoConnection Open(string connectionString)
        {
            if (HasConnectionSource)
                throw new InvalidOperationException("Does not support connection string");
            return LastConnection;
        }
    }

    private static SpoModel BuildModel(ISpoProvider provider) =>
        new SpoModelBuilder().AddModule<TestModule>().Build(provider);

    [Fact]
    public void OpenObjectSpace_WithoutArguments_WhenProviderHasConnectionSource_Succeeds()
    {
        var provider = new FakeProvider("SourceProvider", hasConnectionSource: true);
        var model = BuildModel(provider);

        using var space = model.OpenObjectSpace();
        Assert.NotNull(space);
        Assert.True(provider.LastConnection.EnsureSchemaCalled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAsyncSchemaFailureDisposesTheConnectionAndRedactsTheOuterMessage(bool migrate)
    {
        const string connectionValue = "fixture driver connection value";
        var provider = new FakeProvider("SourceProvider", hasConnectionSource: true);
        var driverError = new InvalidOperationException(connectionValue);
        provider.LastConnection.SchemaFailure = driverError;
        var definition = new SpoModelBuilder().AddModule<TestModule>().Define();
        using var factory = SpoDataLayers.Create(layers => layers.Default(definition, provider));

        var failure = await Assert.ThrowsAsync<SpoModelException>(() => migrate ? factory.MigrateAsync() : factory.ActivateAsync());

        Assert.True(provider.LastConnection.EnsureSchemaCalled);
        Assert.True(provider.LastConnection.Disposed);
        Assert.Equal(SpoModelException.DataLayerOpenFailed, failure.Code);
        Assert.DoesNotContain(connectionValue, failure.Message, StringComparison.Ordinal);
        Assert.Same(driverError, failure.InnerException);
    }

    // D-86: a block needs savepoints; a provider that does not declare them refuses it before a transaction opens
    // (the fake's BeginTransaction would throw NotImplementedException).
    [Fact]
    public async Task ExecuteInTransaction_WhenProviderHasNoSavepoints_ThrowsSPO1001AndOpensNoTransaction()
    {
        var provider = new FakeProvider("Old", hasConnectionSource: true);
        var model = new SpoModelBuilder().AddModule<TestModule>().Build(provider);
        using var space = model.OpenObjectSpace();

        var ex = Assert.Throws<SpoCapabilityMissingException>(() => space.ExecuteInTransaction(_ => Assert.Fail("The block must not run.")));
        Assert.Equal(SpoCapability.Savepoints, ex.Capability);
        Assert.Equal("Old", ex.ProviderName);
        Assert.Equal("SPO1001", ex.Code);
        await Assert.ThrowsAsync<SpoCapabilityMissingException>(() => space.ExecuteInTransactionAsync(_ => Task.FromResult(1)));
    }

    // D-86: a provider that cannot set an isolation level refuses a block that asks for one, before a transaction opens
    // (the fake's BeginTransaction would throw NotImplementedException).
    [Fact]
    public void ExecuteInTransaction_WithIsolation_WhenProviderCannotSetOne_ThrowsSPO1001AndOpensNoTransaction()
    {
        var provider = new FakeProvider("Plain", hasConnectionSource: true)
        {
            Capabilities = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges, SpoCapability.Savepoints },
        };
        var model = new SpoModelBuilder().AddModule<TestModule>().Build(provider);
        using var space = model.OpenObjectSpace();

        var ex = Assert.Throws<SpoCapabilityMissingException>(() => space.ExecuteInTransaction(
            _ => Assert.Fail("The block must not run."),
            new Frelis.SPO.Abstractions.ObjectSpace.SpoTransactionOptions { Isolation = Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.Serializable }));

        Assert.Equal(SpoCapability.TransactionIsolation, ex.Capability);
        Assert.Equal("Plain", ex.ProviderName);
    }

    // The default members of the provider contract (D-64): a connection written before isolation levels existed starts a plain
    // transaction for a start without a level and refuses one with a level; it never starts at another level than asked.
    [Fact]
    public async Task BeginTransactionWithAStart_OnAConnectionWithoutTheOverride_RefusesALevelAndElseBeginsPlainly()
    {
        ISpoConnection connection = new FakeConnection();
        var wait = TimeSpan.FromSeconds(1);
        var withLevel = new SpoTransactionStart(wait, Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel.RepeatableRead);

        Assert.Equal(SpoCapability.TransactionIsolation, Assert.Throws<SpoCapabilityMissingException>(() => connection.BeginTransaction(withLevel)).Capability);
        Assert.Equal(SpoCapability.TransactionIsolation, Assert.Throws<SpoCapabilityMissingException>(() => { _ = connection.BeginTransactionAsync(withLevel, default); }).Capability);
        // Without a level the old member is called (the fake's throws NotImplementedException).
        Assert.Throws<NotImplementedException>(() => connection.BeginTransaction(new SpoTransactionStart(wait)));
        await Assert.ThrowsAsync<NotImplementedException>(() => connection.BeginTransactionAsync(new SpoTransactionStart(wait, null), default));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpoTransactionStart(wait, (Frelis.SPO.Abstractions.ObjectSpace.SpoIsolationLevel)99));
    }

    // D-86: a provider that cannot lock rows (and holds no stronger lock) refuses GetForUpdate with a lock mode before anything is
    // read; it never reads without the lock that was asked for.
    [Fact]
    public async Task GetForUpdate_WhenProviderCannotLockRows_ThrowsSPO1001AndReadsNothing()
    {
        var provider = new FakeProvider("Plain", hasConnectionSource: true);
        var model = new SpoModelBuilder().AddModule<TestModule>().Build(provider);
        using var space = model.OpenObjectSpace();
        var key = new SpoKeyValue(Guid.NewGuid());

        var ex = Assert.Throws<SpoCapabilityMissingException>(() =>
            space.GetForUpdate<Frelis.SPO.Tests.Unit.Entities.GuidLite>(key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive));
        Assert.Equal(SpoCapability.RowLocks, ex.Capability);
        Assert.Equal("Plain", ex.ProviderName);
        Assert.Equal(SpoCapability.RowLocks, (await Assert.ThrowsAsync<SpoCapabilityMissingException>(() =>
            space.GetForUpdateAsync<Frelis.SPO.Tests.Unit.Entities.GuidLite>(key, Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Shared))).Capability);
    }

    // D-86: a class whose server saving hook asks for a row lock needs a provider that can lock rows; the model is refused at
    // activation, not at the first commit.
    private sealed class LockingModule : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
        [
            new EntityMetadata(new EntityId(EntityIdVal), "App.Item", [new PropertyMetadata(1, "Name", typeof(string), false)])
            {
                ServerHookLock = Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.Exclusive,
            },
        ];
    }

    [Fact]
    public void Build_WhenAHookAsksForARowLockAndTheProviderHasNone_ThrowsSPO1001()
    {
        var plain = new FakeProvider("Plain", hasConnectionSource: true);
        var ex = Assert.Throws<SpoCapabilityMissingException>(() => new SpoModelBuilder().AddModule<LockingModule>().Build(plain));
        Assert.Equal(SpoCapability.RowLocks, ex.Capability);
        Assert.Equal("Plain", ex.ProviderName);

        var locking = new FakeProvider("Locking", hasConnectionSource: true)
        {
            Capabilities = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges, SpoCapability.RowLocks },
        };
        Assert.NotNull(new SpoModelBuilder().AddModule<LockingModule>().Build(locking));
        // A model without such a hook does not need the capability.
        Assert.NotNull(new SpoModelBuilder().AddModule<TestModule>().Build(plain));
    }

    [Fact]
    public void OpenObjectSpace_WithConnectionString_WhenProviderRequiresString_Succeeds()
    {
        var provider = new FakeProvider("StringProvider", hasConnectionSource: false);
        var model = BuildModel(provider);

        using var space = model.OpenObjectSpace("Data Source=test.db");
        Assert.NotNull(space);
        Assert.True(provider.LastConnection.EnsureSchemaCalled);
    }

    [Fact]
    public void OpenObjectSpace_WithoutArguments_WhenProviderRequiresString_ThrowsSPO1032()
    {
        var provider = new FakeProvider("SQLiteStub", hasConnectionSource: false);
        var model = BuildModel(provider);

        var ex = Assert.Throws<SpoModelException>(() => model.OpenObjectSpace());
        Assert.Equal(SpoModelException.ConnectionStringMismatch, ex.Code);
        Assert.Equal("SPO1032", ex.Code);
        Assert.Contains("SQLiteStub", ex.Message);
    }

    [Fact]
    public void OpenObjectSpace_WithConnectionString_WhenProviderHasConnectionSource_ThrowsSPO1032()
    {
        var provider = new FakeProvider("PostgreSqlStub", hasConnectionSource: true);
        var model = BuildModel(provider);

        var ex = Assert.Throws<SpoModelException>(() => model.OpenObjectSpace("some-connection-string"));
        Assert.Equal(SpoModelException.ConnectionStringMismatch, ex.Code);
        Assert.Equal("SPO1032", ex.Code);
        Assert.Contains("PostgreSqlStub", ex.Message);
    }

    [Theory]
    [InlineData("en", "The provider 'SQLiteStub' requires a connection string to open an ObjectSpace.")]
    [InlineData("de", "Der Provider 'SQLiteStub' benötigt eine Verbindungszeichenfolge zum Öffnen eines ObjectSpace.")]
    [InlineData("hr", "Pružatelj 'SQLiteStub' zahtijeva niz za povezivanje za otvaranje ObjectSpacea.")]
    [InlineData("es", "El proveedor 'SQLiteStub' requiere una cadena de conexión para abrir un ObjectSpace.")]
    public void ConnectionStringRequired_MessageIsLocalized(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var provider = new FakeProvider("SQLiteStub", hasConnectionSource: false);
            var model = BuildModel(provider);

            var ex = Assert.Throws<SpoModelException>(() => model.OpenObjectSpace());
            Assert.Equal(expected, ex.Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("en", "The provider 'PostgreSqlStub' uses its own connection source; call OpenObjectSpace() without a connection string.")]
    [InlineData("de", "Der Provider 'PostgreSqlStub' verwendet eine eigene Verbindungsquelle; rufen Sie OpenObjectSpace() ohne Verbindungszeichenfolge auf.")]
    [InlineData("hr", "Pružatelj 'PostgreSqlStub' koristi vlastiti izvor povezivanja; pozovite OpenObjectSpace() bez niza za povezivanje.")]
    [InlineData("es", "El proveedor 'PostgreSqlStub' usa su propia fuente de conexión; llame a OpenObjectSpace() sin cadena de conexión.")]
    public void ConnectionStringNotSupported_MessageIsLocalized(string culture, string expected)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var provider = new FakeProvider("PostgreSqlStub", hasConnectionSource: true);
            var model = BuildModel(provider);

            var ex = Assert.Throws<SpoModelException>(() => model.OpenObjectSpace("ignored-string"));
            Assert.Equal(expected, ex.Message);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
