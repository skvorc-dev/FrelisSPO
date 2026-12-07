using System.Collections.ObjectModel;
using System.Linq.Expressions;

namespace Frelis.SPO.Abstractions.Metadata;

/// <summary>Immutable description of one alias property of an entity class, declared with <see cref="SpoAliasAttribute"/> (D-83).</summary>
/// <remarks>Produced by the source generator. Nothing is read by reflection; a query substitutes the expression that <see cref="Create"/> builds. Experimental (D-64).</remarks>
public sealed class AliasMetadata
{
    /// <summary>Creates the description.</summary>
    /// <param name="name">The property name; not empty.</param>
    /// <param name="type">The property type.</param>
    /// <param name="inputs">The names of the stored properties the expression reads.</param>
    /// <param name="create">Builds the expression, a lambda from the entity class to <paramref name="type"/>; the model calls it once.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    public AliasMetadata(string name, Type type, IEnumerable<string> inputs, Func<LambdaExpression> create)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(create);
        Name = name;
        Type = type;
        Inputs = new ReadOnlyCollection<string>(inputs.ToArray());
        Create = create;
    }

    /// <summary>The property name.</summary>
    public string Name { get; }

    /// <summary>The property type.</summary>
    public Type Type { get; }

    /// <summary>The names of the stored properties the expression reads.</summary>
    public IReadOnlyList<string> Inputs { get; }

    /// <summary>Builds the expression: a lambda of one parameter, the entity class, returning <see cref="Type"/>.</summary>
    public Func<LambdaExpression> Create { get; }
}
