using System.Globalization;
using System.Text;
using Frelis.SPO.Abstractions.Query;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Query;

internal sealed record BoundQueryFunction(SpoQueryFunctionRegistration Registration, QueryFunctionTemplate Template);

// Application-owned text is kept separate from operand indices. Rendering obtains each operand through the query renderer.
internal sealed class QueryFunctionTemplate(string[] segments, int[] slots)
{
    internal static QueryFunctionTemplate? Parse(string? expression, int operandCount)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return null;

        var segments = new List<string>();
        var slots = new List<int>();
        var seen = new HashSet<int>();
        var start = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            if (expression[i] == '}')
                return null;
            if (expression[i] != '{')
                continue;

            var end = expression.IndexOf('}', i + 1);
            if (end < 0 || !int.TryParse(expression.AsSpan(i + 1, end - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var slot)
                || slot >= operandCount)
                return null;
            segments.Add(expression[start..i]);
            slots.Add(slot);
            seen.Add(slot);
            i = end;
            start = end + 1;
        }
        if (seen.Count != operandCount)
            return null;
        segments.Add(expression[start..]);
        return new QueryFunctionTemplate([.. segments], [.. slots]);
    }

    internal string Render(Func<int, string> renderOperand)
    {
        var sql = new StringBuilder();
        for (var i = 0; i < slots.Length; i++)
            sql.Append(segments[i]).Append(renderOperand(slots[i]));
        return sql.Append(segments[^1]).ToString();
    }
}


// This node exists only in a local translated query. Saved and remote filters must carry logical names.
internal sealed record RegisteredQueryFunctionExpression(
    BoundQueryFunction Function,
    IReadOnlyList<SpoValueExpression> Operands,
    SpoStorageType StorageType) : SpoValueExpression(StorageType)
{
    public bool Equals(RegisteredQueryFunctionExpression? other) => other is not null
        && Function == other.Function && StorageType == other.StorageType && Operands.SequenceEqual(other.Operands);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Function);
        hash.Add(StorageType);
        foreach (var operand in Operands)
            hash.Add(operand);
        return hash.ToHashCode();
    }
}
