using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Audit;

[SpoEntity("f15d0001-0000-0000-0000-000000000001")]
public sealed partial class AuditOffsetSample : SPOBaseObject
{
    [SpoField(1)] public string Name { get => field; set => SetPropertyValue(nameof(Name), ref field, value); } = "";

    public void SetAuditTimes(DateTime created, DateTime modified, DateTime? deleted)
    {
        CreatedAt = created;
        ModifiedAt = modified;
        DeletedAt = deleted;
    }
}

public sealed class AuditOffsetModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [AuditOffsetSample.SpoMetadata];
}

/// <summary>Unit tests for <c>CreatedAtOffset</c>, <c>ModifiedAtOffset</c>, and <c>DeletedAtOffset</c> views (D-153, card P1.F15.16).</summary>
public sealed class AuditOffsetViewTests
{
    [Fact]
    public void OffsetViewsMatchUtcTimesAndNullDeletedAtAndAreNotPersistentAndAreRefusedInQueries()
    {
        var t0 = new DateTime(2026, 11, 28, 12, 30, 45, DateTimeKind.Utc);
        var t1 = new DateTime(2026, 11, 28, 12, 35, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 28, 12, 40, 0, DateTimeKind.Utc);

        var model = new SpoModelBuilder()
            .AddModule<AuditOffsetModule>()
            .Build(new TranslationOnlyProvider());
        using var space = model.OpenObjectSpace("memory");
        var row = space.CreateObject<AuditOffsetSample>();
        row.SetAuditTimes(t0, t1, null);

        Assert.Equal(new DateTimeOffset(t0, TimeSpan.Zero), row.CreatedAtOffset);
        Assert.Equal(new DateTimeOffset(t1, TimeSpan.Zero), row.ModifiedAtOffset);
        Assert.Equal(TimeSpan.Zero, row.CreatedAtOffset.Offset);
        Assert.Equal(TimeSpan.Zero, row.ModifiedAtOffset.Offset);
        Assert.Null(row.DeletedAtOffset);

        row.SetAuditTimes(t0, t1, t2);
        Assert.Equal(new DateTimeOffset(t2, TimeSpan.Zero), row.DeletedAtOffset);
        Assert.Equal(TimeSpan.Zero, row.DeletedAtOffset!.Value.Offset);

        // Non-persistent: no column, no field number in metadata.
        Assert.DoesNotContain(AuditOffsetSample.SpoMetadata.Properties, p => p.ClrName is nameof(SPOBaseObject.CreatedAtOffset) or nameof(SPOBaseObject.ModifiedAtOffset) or nameof(SPOBaseObject.DeletedAtOffset));

        // Queries using the DateTimeOffset views are refused with SpoQueryNotSupportedException (SPO1013) during translation.
        var cutoff = new DateTimeOffset(t0, TimeSpan.Zero);

        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<AuditOffsetSample>().Where(x => x.CreatedAtOffset > cutoff).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<AuditOffsetSample>().Where(x => x.ModifiedAtOffset > cutoff).ToList());
        Assert.Throws<SpoQueryNotSupportedException>(() => space.Query<AuditOffsetSample>().Where(x => x.DeletedAtOffset != null).ToList());
    }

    private sealed class TranslationOnlyProvider : ISpoProvider
    {
        public string Name => "TranslationOnly";
        public int MaxIdentifierLength => 128;
        public int MaxParameters => 999;
        public IReadOnlySet<SpoCapability> Capabilities { get; } = new HashSet<SpoCapability>(Enum.GetValues<SpoCapability>());
        public ISpoConnection Open(string connectionString) => new StubConnection();
        public Task<ISpoConnection> OpenAsync(string connectionString, CancellationToken cancellationToken = default) => Task.FromResult<ISpoConnection>(new StubConnection());

        private sealed class StubConnection : ISpoConnection
        {
            public void EnsureSchema(SchemaModel model, SpoSchemaMode mode) { }
            public Task EnsureSchemaAsync(SchemaModel model, SpoSchemaMode mode, CancellationToken cancellationToken) => Task.CompletedTask;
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
            public bool Any(SpoQuery query) => throw new NotImplementedException();
            public Task<bool> AnyAsync(SpoQuery query, CancellationToken cancellationToken) => throw new NotImplementedException();
            public object? Aggregate(SpoQuery query, SpoAggregate aggregate, string column) => throw new NotImplementedException();
            public Task<object?> AggregateAsync(SpoQuery query, SpoAggregate aggregate, string column, CancellationToken cancellationToken) => throw new NotImplementedException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
