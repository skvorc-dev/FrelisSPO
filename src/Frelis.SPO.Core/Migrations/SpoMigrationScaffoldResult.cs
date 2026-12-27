using System.Text;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Core.Model;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Migrations;

/// <summary>A scaffolded migration: its steps, its C# class, its SQL script and the snapshot to commit with it (card P1.F9.4b, D-145).</summary>
/// <remarks>
/// Nothing here runs: an administrator reviews the script, the developer commits the class and the snapshot, and <c>Migrate</c> applies
/// the migration (D-68). When anything is <see cref="Refused"/>, there are no steps, no class, no script and no snapshot.
/// </remarks>
public sealed class SpoMigrationScaffoldResult
{
    private readonly string typeName;

    internal SpoMigrationScaffoldResult(string typeName, IReadOnlyList<SpoMigrationOperation> operations, IReadOnlyList<SpoScaffoldRefusal> refused,
        string migrationCode, string script, string snapshot)
    {
        this.typeName = typeName;
        Operations = operations;
        Refused = refused;
        Changes = [.. operations.Select(static o => new SpoScaffoldChange(o.Kind, o.Table, ChangedName(o), o.LosesData))];
        MigrationCode = migrationCode;
        Script = script;
        Snapshot = snapshot;
    }

    /// <summary>The steps of the migration, in the order they run.</summary>
    public IReadOnlyList<SpoScaffoldChange> Changes { get; }

    /// <summary>The changes of the model that cannot be scaffolded; each names the class and the property.</summary>
    public IReadOnlyList<SpoScaffoldRefusal> Refused { get; }

    /// <summary>Whether there is anything to migrate: false when the model equals the previous snapshot, or when a change was refused.</summary>
    public bool HasChanges => Changes.Count > 0;

    /// <summary>Whether a step loses data; the C# class then has <c>AllowDataLoss = true</c> commented out, for the developer to decide.</summary>
    public bool LosesData => Changes.Any(static c => c.LosesData);

    /// <summary>The C# migration class in the authoring form (<see cref="SpoMigration"/>); the same model gives the same text on every run.</summary>
    public string MigrationCode { get; }

    /// <summary>The provider's SQL script of the same steps, in one transaction. It writes no row to the migration history.</summary>
    public string Script { get; }

    /// <summary>The canonical snapshot JSON of the model, to commit with the migration and pass to the next scaffold.</summary>
    public string Snapshot { get; }

    internal IReadOnlyList<SpoMigrationOperation> Operations { get; }

    /// <summary>
    /// Writes <c>&lt;class&gt;.cs</c>, <c>&lt;class&gt;.sql</c> and <c>&lt;class&gt;.snapshot.json</c> into <paramref name="directory"/>:
    /// all three, or none.
    /// </summary>
    /// <param name="directory">An existing directory.</param>
    /// <returns>The paths written; empty when there is nothing to migrate.</returns>
    /// <exception cref="SpoModelException">A change was refused (SPO1142); no file is written.</exception>
    /// <exception cref="IOException">One of the files already exists, or a file cannot be written; nothing is left behind.</exception>
    public IReadOnlyList<string> WriteFiles(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (Refused.Count > 0)
        {
            var first = Refused[0];
            throw new SpoModelException(SpoModelException.ScaffoldRefused,
                CoreMessages.ScaffoldRefused(Refused.Count, first.Property is null ? first.Entity : first.Entity + "." + first.Property));
        }
        if (!HasChanges)
            return [];
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("The directory for the migration files does not exist.");

        var files = new (string Path, string Text)[]
        {
            (Path.Combine(directory, typeName + ".cs"), MigrationCode),
            (Path.Combine(directory, typeName + ".sql"), Script),
            (Path.Combine(directory, typeName + ".snapshot.json"), Snapshot),
        };
        foreach (var (path, _) in files)
            if (File.Exists(path))
                throw new IOException($"The file '{Path.GetFileName(path)}' already exists; a scaffold never overwrites a migration.");

        // Each file is written beside its target under a temporary name, then moved; a failure removes whatever was written.
        var written = new List<string>();
        try
        {
            var temporary = new List<(string From, string To)>();
            foreach (var (path, text) in files)
            {
                var temp = path + ".tmp";
                written.Add(temp);
                File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                temporary.Add((temp, path));
            }
            foreach (var (from, to) in temporary)
            {
                File.Move(from, to);
                written.Add(to);
            }
        }
        catch
        {
            foreach (var path in written)
                File.Delete(path);
            throw;
        }
        return [.. files.Select(static f => f.Path)];
    }

    private static string? ChangedName(SpoMigrationOperation operation) => operation.Kind switch
    {
        SpoMigrationOperationKind.AddColumn or SpoMigrationOperationKind.ChangeMaxLength or SpoMigrationOperationKind.MakeNullable
            or SpoMigrationOperationKind.ChangeColumnDefault => operation.Column!.Name,
        SpoMigrationOperationKind.CreateTable or SpoMigrationOperationKind.DropTable => null,
        SpoMigrationOperationKind.RenameTable => operation.NewName,
        _ => operation.Name,
    };
}
