using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Model;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Model;

// D-122: what the model remembers about checked schemas, with a provider that only counts. The connection string is the database's
// identity here; "none" stands for a database without one (in memory).
public sealed class SchemaCheckOnceTests
{
    private sealed class Module : ISpoModule
    {
        public IEnumerable<EntityMetadata> Entities =>
            [new EntityMetadata(new EntityId(new Guid("0195f0a2-0000-7000-8000-000000000122")), "App.Item", [new PropertyMetadata(1, "Name", typeof(string), false)])];
    }

    private sealed class Counts
    {
        public int Checks;
        public int IdentityReads;
        public int TokenReads;
        public int FailNextChecks;
        public string Token = "t1";
    }

    private class Connection(Counts counts) : ISpoConnection
    {
        public void EnsureSchema(SchemaModel model, SpoSchemaMode mode)
        {
            counts.Checks++;
            if (counts.FailNextChecks > 0)
            {
                counts.FailNextChecks--;
                throw new SpoSchemaMismatchException([new SpoSchemaDifference(SpoSchemaMismatchKind.MissingTable, "Item", null)]);
            }
        }

        public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => throw new NotImplementedException();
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

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class IdentifiedConnection(Counts counts, string? identity) : Connection(counts), ISpoSchemaToken
    {
        private readonly Counts _counts = counts;

        public string? DatabaseIdentity(SpoSchemaMode mode)
        {
            _counts.IdentityReads++;
            return identity;
        }

        public string? ReadSchemaToken(SchemaModel model, SpoSchemaMode mode)
        {
            _counts.TokenReads++;
            return identity is null ? null : identity + "|" + _counts.Token;
        }
    }

    private class Provider(Counts counts, bool identified = true) : ISpoProvider
    {
        public string Name => "Counting";
        public bool HasConnectionSource => false;
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };
        public int MaxIdentifierLength => 63;
        public int MaxParameters => 32766;

        public ISpoConnection Open() => throw new InvalidOperationException();

        public ISpoConnection Open(string connectionString) =>
            identified ? new IdentifiedConnection(counts, connectionString == "none" ? null : connectionString) : new Connection(counts);
    }

    private sealed class PerOpenProvider(Counts counts) : Provider(counts), ISchemaCheckOnEveryOpen
    {
        public bool CheckSchemaOnEveryOpen { get; set; } = true;
    }

    private static SpoModel Model(ISpoProvider provider, bool everyOpen = false, SpoSchemaMode mode = SpoSchemaMode.CreateOrCheck)
    {
        var builder = new SpoModelBuilder().AddModule<Module>().UseSchemaMode(mode);
        if (everyOpen)
            builder = builder.CheckSchemaOnEveryOpen();
        return builder.Build(provider);
    }

    private static void Open(SpoModel model, string database, int times = 1)
    {
        for (var i = 0; i < times; i++)
            model.OpenObjectSpace(database).Dispose();
    }

    [Fact]
    public void ADatabaseIsCheckedAtItsFirstOpenOnlyAndNoTokenIsRead()
    {
        var counts = new Counts();
        var model = Model(new Provider(counts));

        Open(model, "a", times: 5);

        Assert.Equal(1, counts.Checks);
        Assert.Equal(0, counts.TokenReads);
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [Fact]
    public void EachDatabaseIsCheckedOnce()
    {
        var counts = new Counts();
        var model = Model(new Provider(counts));

        Open(model, "a", times: 2);
        Open(model, "b", times: 2);
        Open(model, "a");

        Assert.Equal(2, counts.Checks);
        Assert.Equal(2, model.CheckedSchemaCount);
    }

    [Fact]
    public void ADatabaseWithoutAnIdentityIsCheckedAtEveryOpen()
    {
        var counts = new Counts();
        var model = Model(new Provider(counts));

        Open(model, "none", times: 4);

        Assert.Equal(4, counts.Checks);
        Assert.Equal(0, model.CheckedSchemaCount);
    }

    [Fact]
    public void AConnectionThatTellsNothingIsCheckedAtEveryOpen()
    {
        var counts = new Counts();
        var model = Model(new Provider(counts, identified: false));

        Open(model, "a", times: 3);

        Assert.Equal(3, counts.Checks);
        Assert.Equal(0, model.CheckedSchemaCount);
    }

    [Fact]
    public void AFailedCheckIsNotRememberedAndTheNextOpenChecksAgain()
    {
        var counts = new Counts { FailNextChecks = 2 };
        var model = Model(new Provider(counts));

        Assert.Throws<SpoSchemaMismatchException>(() => Open(model, "a"));
        Assert.Throws<SpoSchemaMismatchException>(() => Open(model, "a"));
        Assert.Equal(0, model.CheckedSchemaCount);
        Open(model, "a", times: 3);

        Assert.Equal(3, counts.Checks);
        Assert.Equal(1, model.CheckedSchemaCount);
    }

    [Fact]
    public void AnotherModeOnTheSameDatabaseIsCheckedAgain()
    {
        var counts = new Counts();
        var model = Model(new Provider(counts));
        Open(model, "a");

        for (var i = 0; i < 2; i++)
            model.OpenOn(new IdentifiedConnection(counts, "a"), null, SpoSchemaMode.CheckOnly).Dispose();
        model.OpenOn(new IdentifiedConnection(counts, "a"), null, SpoSchemaMode.CreateOrCheck).Dispose();

        Assert.Equal(2, counts.Checks);
        Assert.Equal(2, model.CheckedSchemaCount);
    }

    [Fact]
    public void EveryModeIsRememberedIncludingTheHistoryModes()
    {
        foreach (var mode in Enum.GetValues<SpoSchemaMode>())
        {
            var counts = new Counts();
            var model = Model(new Provider(counts), mode: mode);

            Open(model, "a", times: 3);

            Assert.Equal(1, counts.Checks);
        }
    }

    [Fact]
    public void TheRecordIsBounded()
    {
        var counts = new Counts();
        var model = Model(new Provider(counts));

        for (var i = 0; i < 5000; i++)
            Open(model, "db" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(5000, counts.Checks);
        Assert.InRange(model.CheckedSchemaCount, 1, 4096);
    }

    [Fact]
    public void WithTheOptInEveryOpenReadsTheTokenAndAChangedTokenIsCheckedAgain()
    {
        var counts = new Counts();
        var model = Model(new Provider(counts), everyOpen: true);

        Open(model, "a", times: 3);
        Assert.Equal(1, counts.Checks);
        // One read at each open, and one more after the check that was recorded.
        Assert.Equal(4, counts.TokenReads);
        Assert.Equal(0, counts.IdentityReads);

        counts.Token = "t2";
        Open(model, "a", times: 2);

        Assert.Equal(2, counts.Checks);
        Assert.Equal(2, model.CheckedSchemaCount);
    }

    [Fact]
    public void AProviderOptionCanAskForThePerOpenCheck()
    {
        var counts = new Counts();
        var provider = new PerOpenProvider(counts);
        var model = Model(provider);

        Open(model, "a", times: 2);
        counts.Token = "t2";
        Open(model, "a");

        Assert.Equal(2, counts.Checks);
        Assert.True(counts.TokenReads > 0);
        Assert.Equal(0, counts.IdentityReads);
    }

    [Fact]
    public void AProviderThatDoesNotAskLeavesTheDefault()
    {
        var counts = new Counts();
        var model = Model(new PerOpenProvider(counts) { CheckSchemaOnEveryOpen = false });

        Open(model, "a", times: 3);

        Assert.Equal(1, counts.Checks);
        Assert.Equal(0, counts.TokenReads);
    }
}
