using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Files;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;

namespace Frelis.SPO.Tests.Golden;

public enum GoldenStores { Database }

/// <summary>A company-owned class with a photo, so that the file tables of the golden model are company-owned (card P1.F5d.12).</summary>
[SpoEntity("7c1e4a52-3d96-4b08-a1f7-2e5b9d804c11")]
[SpoCompanyOwned]
public partial class GoldenCompanyOwner : SPOBaseObject
{
    [SpoField(1), SpoAssociation("GoldenCompanyOwner-Photo")] public partial SpoImage? Photo { get; set; }
}

public sealed class GoldenCompanyOwnerModule : ISpoModule
{
    public IEnumerable<EntityMetadata> Entities => [GoldenCompanyOwner.SpoMetadata];
}

/// <summary>The file and image tables every provider records (card P1.F5d.1a), with the switches of both types on and off.</summary>
internal static class FileSchemaGolden
{
    public static IReadOnlyList<SchemaTable> Tables(ISpoProvider provider, bool switchesOn) =>
        [.. new SpoModelBuilder().UseFileStorage<GoldenStores>(f => f.SoftDelete<SpoFile>(switchesOn).Versioning<SpoFile>(switchesOn)
                .SoftDelete<SpoImage>(switchesOn).Versioning<SpoImage>(switchesOn))
            .Build(provider).Schema.Tables.Where(static t => t.Name is "spo_file" or "spo_image")];

    /// <summary>The file and content tables of a model in tenant mode with the database store (card P1.F5d.8).</summary>
    public static IReadOnlyList<SchemaTable> TenantTables(ISpoProvider provider) =>
        [.. new SpoModelBuilder().UseTenantMode().UseFileStorage<GoldenStores>(f => f.AddDatabase(GoldenStores.Database).Default(GoldenStores.Database))
            .Build(provider).Schema.Tables.Where(static t => t.Name is "spo_file" or "spo_image" or "spo_file_content" or "spo_image_content")];

    /// <summary>The file and content tables of a model in company mode (and tenant mode) with a company-owned owner of files (card P1.F5d.12).</summary>
    public static IReadOnlyList<SchemaTable> CompanyTables(ISpoProvider provider, bool tenantMode)
    {
        var builder = new SpoModelBuilder().AddModule<GoldenCompanyOwnerModule>().UseCompanyMode()
            .UseFileStorage<GoldenStores>(f => f.AddDatabase(GoldenStores.Database).Default(GoldenStores.Database));
        if (tenantMode)
            builder.UseTenantMode();
        return [.. builder.Build(provider).Schema.Tables.Where(static t => t.Name is "spo_file" or "spo_image" or "spo_file_content" or "spo_image_content")];
    }

    public static string CompanyCase(bool tenantMode) => tenantMode ? "file-schema-company-tenant" : "file-schema-company";

    public const string TenantCase = "file-schema-tenant";

    public static string Case(bool switchesOn) => switchesOn ? "file-schema" : "file-schema-switches-off";
}
