namespace Frelis.SPO.Abstractions.Updates;

/// <summary>When an update script of a module runs relative to the schema migrations of the same update (D-187).</summary>
public enum SpoUpdatePhase
{
    /// <summary>Before the schema migrations: the database still has its old structure, so only raw SQL of the old schema is valid.</summary>
    BeforeSchema = 1,

    /// <summary>After the schema migrations: the database has the structure of the model and the ObjectSpace works as usual.</summary>
    AfterSchema = 2,
}
