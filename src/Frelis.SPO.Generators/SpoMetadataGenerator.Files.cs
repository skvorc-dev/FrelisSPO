using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Frelis.SPO.Generators;

// [SpoFileStorage] and [SpoFileLimit] (D-90, card P1.F5d.3): carried into the metadata as they are written; the model checks them.
public sealed partial class SpoMetadataGenerator
{
    private const string FileStorageAttribute = "Frelis.SPO.Abstractions.Metadata.SpoFileStorageAttribute";
    private const string FileLimitAttribute = "Frelis.SPO.Abstractions.Metadata.SpoFileLimitAttribute";

    private static string? FileStoreExpression(AttributeData? attribute)
    {
        if (attribute is null || attribute.ConstructorArguments.Length != 1)
            return null;
        var value = attribute.ConstructorArguments[0];
        if (value.Kind == TypedConstantKind.Enum && value.Type is { } type)
            return "(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")(" + Convert.ToString(value.Value, CultureInfo.InvariantCulture) + ")";
        // Anything else is not a member of an enum: the model refuses it, so the value itself does not matter.
        return value.IsNull ? null : SymbolDisplay.FormatLiteral(attribute.ConstructorArguments[0].Value?.ToString() ?? string.Empty, quote: true);
    }

    private static string? FileLimitExpression(AttributeData? attribute)
    {
        if (attribute is null)
            return null;
        var size = "null";
        var types = new List<string>();
        if (attribute.ConstructorArguments.Length == 2)
        {
            if (attribute.ConstructorArguments[0].Value is string written)
                size = SymbolDisplay.FormatLiteral(written, quote: true);
            if (!attribute.ConstructorArguments[1].IsNull)
                foreach (var one in attribute.ConstructorArguments[1].Values)
                    types.Add(SymbolDisplay.FormatLiteral(one.Value as string ?? string.Empty, quote: true));
        }
        var pixels = attribute.NamedArguments.FirstOrDefault(static a => a.Key == "MaxPixels").Value.Value is long most ? most : 0L;
        return "new " + MetadataNamespace + ".SpoFileLimitMetadata(" + size + ", " + pixels.ToString(CultureInfo.InvariantCulture) + "L"
            + string.Concat(types.Select(static t => ", " + t)) + ")";
    }

    private static (string? Store, EquatableArray<string> Limits) FileDeclarationsOf(INamedTypeSymbol symbol)
    {
        string? store = null;
        var limits = ImmutableArray.CreateBuilder<string>();
        for (var type = symbol; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
        {
            store ??= FileStoreExpression(type.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == FileStorageAttribute));
            if (FileLimitExpression(type.GetAttributes().FirstOrDefault(static a => a.AttributeClass?.ToDisplayString() == FileLimitAttribute)) is { } limit)
                limits.Add(limit);
        }
        return (store, new(limits.ToImmutable()));
    }
}
