using System.Text.Json;
using System.Text.Json.Serialization;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Tooling;

/// <summary>A provider-neutral database catalog for scaffolding and review.</summary>
public sealed class SpoCatalogModel
{
    /// <summary>Creates a catalog with deterministic ordering of its tables and views.</summary>
    /// <param name="tables">The table definitions to copy into the catalog.</param>
    /// <param name="views">The view definitions to copy into the catalog.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tables"/> or <paramref name="views"/> is null.</exception>
    public SpoCatalogModel(IReadOnlyList<SpoCatalogTable> tables, IReadOnlyList<SpoCatalogView> views)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(views);
        Tables = tables.OrderBy(static table => table.Schema, StringComparer.Ordinal)
            .ThenBy(static table => table.Name, StringComparer.Ordinal).ToArray();
        Views = views.OrderBy(static view => view.Schema, StringComparer.Ordinal)
            .ThenBy(static view => view.Name, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Tables in ordinal schema and table name order.</summary>
    public IReadOnlyList<SpoCatalogTable> Tables { get; }

    /// <summary>Views in ordinal schema and view name order.</summary>
    public IReadOnlyList<SpoCatalogView> Views { get; }

    /// <summary>Serializes this catalog to deterministic, indented JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, CatalogJsonContext.Default.SpoCatalogModel);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    NewLine = "\n", UseStringEnumConverter = true)]
[JsonSerializable(typeof(SpoCatalogModel))]
[JsonSerializable(typeof(string[]))]
internal sealed partial class CatalogJsonContext : JsonSerializerContext;

internal sealed class CatalogStorageTypeJsonConverter : JsonConverter<SpoStorageType?>
{
    public override bool HandleNull => true;

    public override SpoStorageType? Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;
        var name = reader.GetString();
        if (name == "unsupported")
            return null;
        if (Enum.TryParse<SpoStorageType>(name, ignoreCase: false, out var type) && Enum.IsDefined(type))
            return type;
        throw new JsonException("Unknown catalog storage type.");
    }

    public override void Write(Utf8JsonWriter writer, SpoStorageType? value,
        JsonSerializerOptions options) =>
        writer.WriteStringValue(value?.ToString() ?? "unsupported");
}
