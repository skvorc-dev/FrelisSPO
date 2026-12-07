using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Tests.Conformance.Security;
using Xunit;

namespace Frelis.SPO.Tests.Conformance;

/// <summary>
/// One model configuration on every provider (D-153, card P1.F9.1c): storage formats apply only where the provider has no native
/// type, so on PostgreSQL and SQL Server a model with text formats fits a database created without them.
/// </summary>
public abstract class NativeTypeFormatTests(ProviderFixture fixture) : ConformanceTests(fixture)
{
    private static readonly SpoStorageFormats TextFormats = new()
    {
        Guid = SpoGuidFormat.TextLower,
        DateTime = SpoDateTimeFormat.TextUtc,
        DateTimeOffset = SpoDateTimeOffsetFormat.TextUtc,
    };

    private ISpoObjectSpace Open(SpoStorageFormats? formats, SpoSchemaMode mode)
    {
        var builder = new SpoModelBuilder().AddModule<FormatModule>().UseSchemaMode(mode);
        return (formats is null ? builder : builder.UseStorageFormats(formats)).Build(NewProvider()).OpenObjectSpace(Db);
    }

    [ConformanceFact]
    public void TextFormatsFitADatabaseCreatedWithoutThemWhereTheProviderHasNativeTypes()
    {
        Guid id;
        var seen = new DateTimeOffset(2026, 11, 16, 9, 30, 15, 123, TimeSpan.Zero);
        using (var space = Open(null, SpoSchemaMode.CreateOrCheck))
        {
            var record = space.CreateObject<FormatRecord>();
            (record.Name, record.Seen, record.Due) = ("ann", seen, seen.UtcDateTime);
            space.CommitChanges();
            id = record.Id;
        }
        var before = Db.SchemaFingerprint();

        if (Db.StoresTimeAsText)
        {
            // The provider without native types stores the formats as they say: the database without them is a difference.
            var ex = Assert.Throws<SpoSchemaMismatchException>(() => Open(TextFormats, SpoSchemaMode.CheckOnly));
            Assert.Equal(SpoSchemaMismatchKind.ColumnDiffers, ex.Kind);
            Assert.NotNull(ex.Column);
        }
        else
        {
            using var space = Open(TextFormats, SpoSchemaMode.CheckOnly);
            var loaded = space.GetObjectByKey<FormatRecord>(id)!;
            Assert.Equal(("ann", seen, seen.UtcDateTime), (loaded.Name, loaded.Seen, loaded.Due));
            Assert.Equal(["ann"], space.Query<FormatRecord>().Where(r => r.Id == id && r.Seen == seen).Select(r => r.Name).ToList());
        }
        Assert.Equal(before, Db.SchemaFingerprint());
    }
}
