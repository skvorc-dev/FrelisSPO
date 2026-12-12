using Frelis.SPO.Abstractions.Audit;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.SQLite;

/// <summary>An audited class with a column a trigger fills from the one a bulk update sets.</summary>
[SpoEntity("3f7b2e84-9c1d-4a56-b8e0-6d2a5c9f1e31")]
[SpoAudit(SpoAuditLevel.Values)]
public partial class BdvItem : SPOLiteObject<int>
{
    [SpoField(1)] public int Number { get => field; set => SetPropertyValue(nameof(Number), ref field, value); }
    [SpoField(2), SpoDatabaseValue(SpoDatabaseValueOn.InsertOrUpdate)] public int? Doubled => GetPropertyValue(nameof(Doubled), ref doubled);
    private int? doubled;
}

public sealed class BdvModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [BdvItem.SpoMetadata];
}

/// <summary>Reconstruction through a bulk update on SQLite (card P1.CR.15): the columns the database fills are not read from the row after it.</summary>
public sealed class BulkAuditDatabaseValueTests
{
    [Fact]
    public async Task AGetStateAtThroughABulkUpdateDoesNotKnowAColumnTheDatabaseFilledFromTheSetField()
    {
        using var database = new SqliteFixture().CreateDatabase();
        var definition = new SpoModelBuilder().AddModule<BdvModule>().UseAudit(SpoAuditLevel.Values, a => a.NoSeals()).Define();
        using var factory = SpoDataLayers.Create(d => d.Default(definition, database.CreateProvider(), database.ConnectionString, o => o.AllowSystemObjectSpace = true));
        using (var create = factory.CreateObjectSpace())
        {
            create.CreateObject<BdvItem>(1).Number = 3; // the first commit creates the schema
            create.CommitChanges();
        }
        // The application's trigger, as for a computed column: the column follows the number.
        database.Execute("CREATE TRIGGER \"bdv_updated\" AFTER UPDATE OF \"Number\" ON \"BdvItem\" BEGIN UPDATE \"BdvItem\" SET \"Doubled\" = new.\"Number\" * 2 WHERE \"Id\" = new.\"Id\"; END");
        using (var set = factory.CreateObjectSpace())
        {
            await Task.Delay(30);
            var before = DateTime.UtcNow;
            await Task.Delay(30);
            await set.Query<BdvItem>().ExecuteUpdateAsync(s => s.Set(x => x.Number, 10));

            using var sys = factory.CreateSystemObjectSpace("bulk-state-database-value");
            var row = sys.GetObjectByKey<BdvItem>(1)!;
            Assert.Equal(20, row.Doubled);
            var state = await sys.Audit.GetStateAtAsync(row, before);
            Assert.NotNull(state);
            Assert.NotEqual(SpoAuditFieldStatus.Known, state!.GetField("Number")!.Status);
            Assert.NotEqual(SpoAuditFieldStatus.Known, state.GetField("Doubled")!.Status);
        }
    }
}
