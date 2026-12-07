namespace Frelis.SPO.Abstractions.Entities;

/// <summary>Declares the projection that defines a read-only view.</summary>
/// <typeparam name="TSelf">The view row type.</typeparam>
public interface ISpoView<TSelf> where TSelf : class, ISpoView<TSelf>
{
    /// <summary>Defines the view from mapped sources and projects its rows.</summary>
    /// <param name="s">The source of entities and views used in the definition.</param>
    /// <returns>The query expression that defines the view.</returns>
    static abstract IQueryable<TSelf> Define(ISpoViewSource s);
}
