using System.Linq.Expressions;

namespace Frelis.SPO.Abstractions.Query;

/// <summary>Collects the assignments of one <c>ExecuteUpdate</c> call (D-137, card P1.F22.1): which field gets which value.</summary>
/// <typeparam name="T">The entity type the query reads.</typeparam>
/// <remarks>
/// A value is a constant or a captured variable (it travels as a parameter), or an expression over the same row: stored fields, constants,
/// <c>+ - *</c> on integer types and <c>??</c>. Anything else is refused with <c>SPO1013</c> when the call runs. The builder only records;
/// nothing is evaluated until <c>ExecuteUpdate</c> runs.
/// </remarks>
public sealed class SpoSetBuilder<T> where T : class
{
    private readonly List<(LambdaExpression Property, LambdaExpression? Expression, object? Value)> entries = [];

    internal IReadOnlyList<(LambdaExpression Property, LambdaExpression? Expression, object? Value)> Entries => entries;

    /// <summary>Sets <paramref name="property"/> to <paramref name="value"/>, sent as a parameter.</summary>
    /// <typeparam name="TValue">The type of the field.</typeparam>
    /// <param name="property">A lambda that names one field: <c>x =&gt; x.Name</c>.</param>
    /// <param name="value">The new value; <c>null</c> for a nullable field.</param>
    /// <returns>This builder.</returns>
    public SpoSetBuilder<T> Set<TValue>(Expression<Func<T, TValue>> property, TValue value)
    {
        ArgumentNullException.ThrowIfNull(property);
        entries.Add((property, null, value));
        return this;
    }

    /// <summary>Sets <paramref name="property"/> to a value worked out in the database from the same row: <c>x =&gt; x.Amount + 1</c>.</summary>
    /// <typeparam name="TValue">The type of the field.</typeparam>
    /// <param name="property">A lambda that names one field.</param>
    /// <param name="value">The expression over the row.</param>
    /// <returns>This builder.</returns>
    public SpoSetBuilder<T> Set<TValue>(Expression<Func<T, TValue>> property, Expression<Func<T, TValue>> value)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        entries.Add((property, value, null));
        return this;
    }
}
