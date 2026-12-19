namespace Frelis.SPO.Core.Sql;

/// <summary>The sizes a padded key list is rendered with (card P1.F6.7).</summary>
internal static class KeyListBuckets
{
    /// <summary>The slots of a list of <paramref name="count"/> keys: 0, 1, 2, 4, 8, 16, 32, 64, then steps of 128.</summary>
    public static int Slots(int count) => count switch
    {
        <= 2 => count,
        <= 4 => 4,
        <= 8 => 8,
        <= 16 => 16,
        <= 32 => 32,
        <= 64 => 64,
        _ => (count + 127) / 128 * 128,
    };

    /// <summary>The slots a list of <paramref name="count"/> keys takes on a dialect: its bucket where it pads lists, else the count itself.</summary>
    public static int Slots(ISqlDialect dialect, int count) => dialect.PadsKeyLists && !dialect.KeyListsAreArrays ? Slots(count) : count;

    /// <summary>The SQL shape of a single-column key list, keeping the empty case distinct on every provider.</summary>
    public static int Shape(ISqlDialect? dialect, Abstractions.Schema.SchemaColumn column, int count) =>
        count == 0 || dialect is null ? count : dialect.KeyListIsArray(column) ? 1 : Slots(dialect, count);

    /// <summary>
    /// The most keys a statement can take when only <paramref name="available"/> slots fit: the largest bucket that is not over it where the dialect
    /// pads lists, else <paramref name="available"/>. A batch of that size needs no padding and a smaller last batch pads to at most the same size.
    /// </summary>
    public static int Fit(ISqlDialect dialect, int available) =>
        !dialect.PadsKeyLists || dialect.KeyListsAreArrays || available < 1 ? available : Fit(available);

    /// <summary>The largest bucket that is not over <paramref name="available"/>.</summary>
    public static int Fit(int available)
    {
        if (available >= 128)
            return available / 128 * 128;
        var bucket = 1;
        while (bucket * 2 <= available)
            bucket *= 2;
        return bucket;
    }
}
