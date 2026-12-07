namespace Frelis.SPO.Abstractions.Entities;

/// <summary>Supplies mapped sources to a view definition.</summary>
public interface ISpoViewSource
{
    /// <summary>Returns a query root for the given mapped entity or view type.</summary>
    /// <typeparam name="T">The source row type.</typeparam>
    /// <returns>A query root for the source.</returns>
    IQueryable<T> Query<T>() where T : class;
}
