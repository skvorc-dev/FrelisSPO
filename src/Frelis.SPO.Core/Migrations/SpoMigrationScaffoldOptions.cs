namespace Frelis.SPO.Core.Migrations;

/// <summary>What the migration scaffolder names the migration it writes (card P1.F9.4b).</summary>
/// <remarks>Every name is checked before anything is compared, so the C# it writes always has the authoring form.</remarks>
public sealed class SpoMigrationScaffoldOptions
{
    /// <summary>The migration stream; the application's own stream is <c>app</c>.</summary>
    public string Stream { get; init; } = "app";

    /// <summary>The version of the migration in its stream, greater than the last one.</summary>
    public long Version { get; init; } = 1;

    /// <summary>The name of the migration, a C# identifier: the class is named after it unless <see cref="ClassName"/> is set.</summary>
    public required string Name { get; init; }

    /// <summary>The namespace of the migration class.</summary>
    public string Namespace { get; init; } = "Migrations";

    /// <summary>The name of the migration class and of the files <see cref="SpoMigrationScaffoldResult.WriteFiles(string)"/> writes; null for <see cref="Name"/>.</summary>
    public string? ClassName { get; init; }

    internal string TypeName => ClassName ?? Name;

    internal void Validate()
    {
        if (string.IsNullOrEmpty(Stream) || !Stream.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw new ArgumentException("The stream has only ASCII letters, digits, '_', '-' and '.'.", nameof(Stream));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Version, nameof(Version));
        if (!IsIdentifier(Name))
            throw new ArgumentException("The name is a C# identifier of ASCII letters, digits and '_'.", nameof(Name));
        if (ClassName is not null && !IsIdentifier(ClassName))
            throw new ArgumentException("The class name is a C# identifier of ASCII letters, digits and '_'.", nameof(ClassName));
        if (string.IsNullOrEmpty(Namespace) || !Namespace.Split('.').All(IsIdentifier))
            throw new ArgumentException("The namespace is C# identifiers joined by '.'.", nameof(Namespace));
    }

    // ASCII only, so a name can never be a lookalike or a keyword-escape trick; the C# keywords are refused by the compiler, not here.
    private static bool IsIdentifier(string? name) =>
        !string.IsNullOrEmpty(name) && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
