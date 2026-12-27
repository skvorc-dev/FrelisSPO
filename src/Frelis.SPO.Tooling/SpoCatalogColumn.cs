using System.Text.Json.Serialization;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Tooling;

/// <summary>A column as reported by an existing database.</summary>
/// <param name="name">The exact database column name.</param>
/// <param name="nativeType">The declared type as reported by the provider.</param>
/// <param name="storageType">A known storage type, or null when the native type is unsupported.</param>
/// <param name="isNullable">Whether the column accepts null.</param>
/// <param name="maxLength">The declared maximum length of a string, when available.</param>
/// <param name="precision">The declared decimal precision, when available.</param>
/// <param name="scale">The declared decimal scale, when available.</param>
/// <param name="defaultSql">The native default expression, when declared.</param>
/// <param name="keyGeneration">The key generation mechanism reported by the database.</param>
/// <param name="isComputed">Whether the value is generated from a computed expression.</param>
public sealed class SpoCatalogColumn(
    string name,
    string nativeType,
    SpoStorageType? storageType,
    bool isNullable,
    int? maxLength,
    int? precision,
    int? scale,
    string? defaultSql,
    SpoCatalogKeyGeneration keyGeneration,
    bool isComputed)
{
    /// <summary>The exact database column name.</summary>
    public string Name { get; } = name;

    /// <summary>The declared type as reported by the provider.</summary>
    public string NativeType { get; } = nativeType;

    /// <summary>A known storage type, or null when the native type is unsupported.</summary>
    [JsonConverter(typeof(CatalogStorageTypeJsonConverter))]
    public SpoStorageType? StorageType { get; } = storageType;

    /// <summary>Whether the column accepts null.</summary>
    public bool IsNullable { get; } = isNullable;

    /// <summary>The declared maximum length of a string, when available.</summary>
    public int? MaxLength { get; } = maxLength;

    /// <summary>The declared decimal precision, when available.</summary>
    public int? Precision { get; } = precision;

    /// <summary>The declared decimal scale, when available.</summary>
    public int? Scale { get; } = scale;

    /// <summary>The native default expression, when declared.</summary>
    public string? DefaultSql { get; } = defaultSql;

    /// <summary>The key generation mechanism reported by the database.</summary>
    public SpoCatalogKeyGeneration KeyGeneration { get; } = keyGeneration;

    /// <summary>Whether the value is generated from a computed expression.</summary>
    public bool IsComputed { get; } = isComputed;
}
