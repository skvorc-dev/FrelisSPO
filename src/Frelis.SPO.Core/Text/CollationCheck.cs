using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Text;

/// <summary>The activation rules of declared collations (D-154): fail closed wherever the order could not be the declared one.</summary>
internal static class CollationCheck
{
    /// <summary>Checks every collated column of <paramref name="tables"/> and hands the collations to the provider.</summary>
    /// <param name="tables">The model's tables.</param>
    /// <param name="provider">The model's provider.</param>
    /// <returns>The collations a query of the model may order by: the declared ones and the general Unicode order, or none on a provider
    /// without FrankenSPO collations.</returns>
    /// <exception cref="SpoModelException">SPO1233 for a provider without FrankenSPO collations, SPO1232 for a collation this process
    /// cannot provide, SPO1237 for a culture the provider has no native collation for.</exception>
    public static OrderingCollations Check(IReadOnlyList<SchemaTable> tables, ISpoProvider provider)
    {
        var used = new List<TextCollation>();
        foreach (var table in tables)
            foreach (var column in table.Columns)
            {
                if (column.Collation is not { } name)
                    continue;
                if (provider is not ITextCollationProvider collations)
                    throw new SpoModelException(SpoModelException.CollationNotSupported, CoreMessages.ModelCollationNotSupported(table.Name, column.Name, provider.Name));
                var collation = TextCollation.TryResolve(name, column.CollationIgnoresCase, collations.InvariantGlobalization)
                    ?? throw new SpoModelException(SpoModelException.CollationUnavailable, CoreMessages.ModelCollationUnavailable(table.Name, column.Name,
                        TextCollation.IsValidName(name) ? name : "?", collations.InvariantGlobalization));
                if (!collations.Supports(collation))
                    throw new SpoModelException(SpoModelException.CollationNoNative, CoreMessages.ModelCollationNoNative(table.Name, column.Name, name, provider.Name));
                collations.Use(collation);
                used.Add(collation);
            }
        if (provider is not ITextCollationProvider textProvider)
            return OrderingCollations.None;
        // The general Unicode order, both case rules, is on every connection of a provider that registers it (none under invariant
        // globalization); a provider that creates collations in its schema has only the declared ones (card P1.F18.20).
        if (!textProvider.HasDefaultCollations)
            return OrderingCollations.Of(used);
        foreach (var ignoreCase in (ReadOnlySpan<bool>)[false, true])
            if (TextCollation.TryResolve(Abstractions.Metadata.SpoCollationAttribute.Unicode, ignoreCase, textProvider.InvariantGlobalization) is { } unicode)
                used.Add(unicode);
        return OrderingCollations.Of(used);
    }
}
