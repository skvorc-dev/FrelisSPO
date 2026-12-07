namespace Frelis.SPO.Core.Sql;

/// <summary>Lets a provider hand the ObjectSpace its statement renderer without a connection, so <c>ToSqlString</c> shows the text a query would run (card P1.F18.8).</summary>
/// <remarks>Internal: a provider reaches it through <c>InternalsVisibleTo</c>. The renderer is the one the provider's connections use, so the text is the one that runs.</remarks>
internal interface ISqlRendererProvider
{
    /// <summary>The provider's renderer.</summary>
    SqlRenderer Renderer { get; }

    /// <summary>The type the driver would be given for a parameter value of a rendered statement; null for a database NULL.</summary>
    Type? ParameterType(object stored) => stored is DBNull ? null : stored.GetType();
}
