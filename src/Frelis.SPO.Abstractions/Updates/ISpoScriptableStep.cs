namespace Frelis.SPO.Abstractions.Updates;

/// <summary>Lets an update script or seeder declare equivalent SQL for administrator-generated scripts.</summary>
public interface ISpoScriptableStep
{
    /// <summary>Returns the application-authored SQL for the named provider, or null when the step cannot be scripted for it.</summary>
    /// <param name="provider">The provider name, as reported by the configured provider.</param>
    /// <remarks>
    /// Return trusted SQL independent of database contents. The returned SQL runs in the transaction of the step, so it must
    /// leave transaction control to the script. It must have the same effect as running the step as C#.
    /// </remarks>
    string? GetScriptSql(string provider);
}
