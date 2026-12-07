namespace Frelis.SPO.Abstractions.Query;

/// <summary>A raw SQL read that has not run yet (D-136, card P1.F21.1; experimental, D-64). Nothing composes on top: there is no <c>IQueryable</c>.</summary>
/// <typeparam name="T">A scalar type: <see cref="bool"/>, <see cref="int"/>, <see cref="long"/>, <see cref="double"/>, <see cref="decimal"/>, <see cref="string"/>,
/// <see cref="Guid"/>, a date or time type or <c>byte[]</c>, or the nullable form of a value type. The statement returns one column.</typeparam>
/// <remarks>
/// Raw SQL sees the stored formats, not the CLR types, and is a trust boundary: its text is the application's. The call runs on the
/// ObjectSpace's connection, inside the open transaction block when there is one. Nothing it reads is tracked.
/// </remarks>
public interface ISpoSqlQuery<T>
{
    /// <summary>Runs the statement and returns every row.</summary>
    /// <returns>The values in the order the database returns them.</returns>
    List<T> ToList();

    /// <summary>The async twin of <see cref="ToList"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The values.</returns>
    Task<List<T>> ToListAsync(CancellationToken cancellationToken = default);

    /// <summary>Runs the statement and returns the first row, or the default when there is none.</summary>
    /// <returns>The first value or <c>default</c>.</returns>
    T? FirstOrDefault();

    /// <summary>The async twin of <see cref="FirstOrDefault"/>.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The first value or <c>default</c>.</returns>
    Task<T?> FirstOrDefaultAsync(CancellationToken cancellationToken = default);

    /// <summary>The rows as an async sequence. The statement runs when the enumeration starts and reads all rows first.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The values.</returns>
    IAsyncEnumerable<T> AsAsyncEnumerable(CancellationToken cancellationToken = default);
}
