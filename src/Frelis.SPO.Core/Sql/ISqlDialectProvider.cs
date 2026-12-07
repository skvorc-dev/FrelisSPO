namespace Frelis.SPO.Core.Sql;

/// <summary>Allows a provider connection to expose its SQL dialect to the ObjectSpace and query pipeline.</summary>
internal interface ISqlDialectProvider
{
    ISqlDialect Dialect { get; }
}
