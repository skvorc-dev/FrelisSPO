namespace Frelis.SPO.Core.Query;

/// <summary>Expression markers for application-registered query functions.</summary>
public static class SpoQueryFunctions
{
    /// <summary>Calls a registered scalar function in a database query.</summary>
    /// <typeparam name="TResult">The registration's result type.</typeparam>
    /// <param name="name">The logical name registered in the model.</param>
    /// <param name="operands">The function operands in their declared order.</param>
    /// <returns>The database result.</returns>
    /// <exception cref="SpoQueryNotSupportedException">The call is evaluated outside a database query.</exception>
    public static TResult Call<TResult>(string name, params object?[] operands) =>
        throw SpoQueryNotSupportedException.ForOperator("registered scalar function");

    /// <summary>Calls a registered aggregate over the visible children of a row in a database query.</summary>
    /// <typeparam name="TResult">The registration's result type.</typeparam>
    /// <typeparam name="TChild">The child entity type.</typeparam>
    /// <param name="children">A collection of the current row.</param>
    /// <param name="name">The logical name registered in the model.</param>
    /// <param name="operands">The child fields and constants in slot order, written as an array expression.</param>
    /// <returns>The database result.</returns>
    /// <exception cref="SpoQueryNotSupportedException">The call is evaluated outside a database query.</exception>
    public static TResult Aggregate<TResult, TChild>(IEnumerable<TChild> children, string name, Func<TChild, object?[]> operands) =>
        throw SpoQueryNotSupportedException.ForOperator("registered child aggregate");
}
