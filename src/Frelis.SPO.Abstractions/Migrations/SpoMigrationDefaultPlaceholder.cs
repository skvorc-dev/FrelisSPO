namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>
/// The default of an added column that is not nullable, which the migration scaffolder cannot know (card P1.F9.4b): the developer fills
/// it in. A scaffolded C# migration names <see cref="Text"/>, which does not compile, and its script shows <see cref="SqlText"/> where the
/// literal goes: a column name in a default, which no database accepts (SQLite would take a bare word as text, so it is in parentheses).
/// </summary>
internal sealed class SpoMigrationDefaultPlaceholder
{
    /// <summary>The word that stands for the missing value in the C# migration.</summary>
    internal const string Text = "FILL_IN_DEFAULT_VALUE";

    /// <summary>The placeholder in the SQL script, where the default's literal goes.</summary>
    internal const string SqlText = "(" + Text + ")";

    internal static SpoMigrationDefaultPlaceholder Instance { get; } = new();

    private SpoMigrationDefaultPlaceholder()
    {
    }

    public override string ToString() => Text;
}
