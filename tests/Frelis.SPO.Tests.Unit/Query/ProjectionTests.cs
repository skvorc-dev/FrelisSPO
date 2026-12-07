using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Xunit;

namespace Frelis.SPO.Tests.Unit.Query;

public sealed class ProjectionTests
{
    private sealed class CustomRow
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public Uri? Endpoint { get; set; }
    }

    private static EntityInfo BuildInfo()
    {
        var metadata = new EntityMetadata(
            new EntityId(new Guid("10000000-0000-0000-0000-000000000001")),
            typeof(CustomRow).FullName!.Replace('+', '.'),
            [
                new PropertyMetadata(1_000_001, nameof(CustomRow.Id), typeof(Guid), isNullable: false),
                new PropertyMetadata(1, nameof(CustomRow.Name), typeof(string), isNullable: false),
                new PropertyMetadata(2, nameof(CustomRow.Endpoint), typeof(Uri), isNullable: true),
            ]);
        var table = new SchemaTable(
            "CustomRow",
            [
                new SchemaColumn("Id", SpoStorageType.Guid, IsNullable: false),
                new SchemaColumn("Name", SpoStorageType.String, IsNullable: false),
                new SchemaColumn("Endpoint", SpoStorageType.String, IsNullable: true),
            ],
            ["Id"]);
        return new EntityInfo(metadata, table, new SpoBaseObjectOptions(), SpoNamingConvention.None);
    }

    [Fact]
    public void PropertyWithoutTypedReaderSkipsTypedDelegateAndUsesBoxedBuild()
    {
        var info = BuildInfo();
        Expression<Func<CustomRow, string>> supported = r => r.Name;
        var typedProjection = Projection.Parse(supported, info);
        Assert.NotNull(typedProjection.Reader<string>());

        Expression<Func<CustomRow, Uri?>> unsupported = r => r.Endpoint;
        var boxedProjection = Projection.Parse(unsupported, info);
        Assert.Null(boxedProjection.Reader<Uri?>());

        var uri = new Uri("https://example.test/api");
        Assert.Same(uri, boxedProjection.Build([uri]));
        Assert.Null(boxedProjection.Build([null]));
    }
}
