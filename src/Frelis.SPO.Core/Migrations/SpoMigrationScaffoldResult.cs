using System.Text;
using Frelis.SPO.Abstractions.Entities;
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
    /// Writes <c>&lt;class&gt;.cs</c>, <c>&lt;class&gt;.sql</c> and <c>&lt;class&gt;.snapshot.json</c> into
    /// <paramref name="directory"/>. The three files are written together.
    /// </summary>
    /// <param name="directory">The output directory. Created when it does not exist and there are files to write.</param>
    /// <returns>The paths written. The list is empty when there is nothing to migrate.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="directory"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is empty or whitespace.</exception>
    /// <exception cref="SpoModelException">A change was refused (<c>SPO1142</c>).</exception>
    /// <exception cref="IOException">A destination file already exists or a file could not be written. The scaffold's
    /// output is discarded on failure.</exception>
    public IReadOnlyList<string> WriteFiles(string directory) =>
        WriteFiles(directory, static staging => Directory.Delete(staging, recursive: true));

    internal IReadOnlyList<string> WriteFiles(string directory, Action<string> deleteStaging)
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

        (string Name, string Text)[] files =
        [
            (typeName + ".cs", MigrationCode),
            (typeName + ".sql", Script),
            (typeName + ".snapshot.json", Snapshot),
        ];
        var paths = files.Select(file => Path.Combine(directory, file.Name)).ToArray();
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        while (!Directory.Exists(destination))
        {
            if (TryWriteNewDirectory(destination, files, deleteStaging))
                return paths;
        }

        WriteInExistingDirectory(destination, files, deleteStaging);
        return paths;
    }

    private static bool TryWriteNewDirectory(string destination, IReadOnlyList<(string Name, string Text)> files, Action<string> deleteStaging)
    {
        var firstMissing = destination;
        var parent = Path.GetDirectoryName(firstMissing);
        while (parent is not null && !Directory.Exists(parent))
        {
            firstMissing = parent;
            parent = Path.GetDirectoryName(firstMissing);
        }
        if (parent is null)
            throw new IOException("The migration output path has no existing parent directory.");

        // Publish the missing directory hierarchy only once all files have been written.
        var staging = CreateStagingDirectory(parent);
        var published = false;
        try
        {
            var output = Path.Combine(staging, Path.GetRelativePath(firstMissing, destination));
            Directory.CreateDirectory(output);
            WriteStagedFiles(output, files);
            try
            {
                Directory.Move(staging, firstMissing);
                published = true;
                return true;
            }
            catch (IOException) when (Directory.Exists(firstMissing))
            {
                // A concurrent writer made this part of the hierarchy. Retry against the directory it published.
                return false;
            }
        }
        finally
        {
            if (!published)
                TryDeleteStagingDirectory(staging, deleteStaging);
        }
    }

    private static void WriteInExistingDirectory(string destination, IReadOnlyList<(string Name, string Text)> files, Action<string> deleteStaging)
    {
        foreach (var (name, _) in files)
        {
            if (File.Exists(Path.Combine(destination, name)))
                throw new IOException($"The file '{name}' already exists; a scaffold never overwrites a migration.");
        }

        var staging = CreateStagingDirectory(destination);
        var published = new List<string>(files.Count);
        try
        {
            WriteStagedFiles(staging, files);
            foreach (var (name, _) in files)
            {
                var path = Path.Combine(destination, name);
                File.Move(Path.Combine(staging, name), path);
                published.Add(path);
            }
        }
        catch
        {
            foreach (var path in published)
                File.Delete(path);
            throw;
        }
        finally
        {
            TryDeleteStagingDirectory(staging, deleteStaging);
        }
    }

    private static void TryDeleteStagingDirectory(string staging, Action<string> deleteStaging)
    {
        try
        {
            deleteStaging(staging);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A staging directory can remain for manual cleanup. Preserve the outcome of the write.
        }
    }

    private static string CreateStagingDirectory(string parent) =>
        Directory.CreateDirectory(Path.Combine(parent, ".spo-scaffold-" + SpoGuid.NewVersion7().ToString("N"))).FullName;

    private static void WriteStagedFiles(string directory, IReadOnlyList<(string Name, string Text)> files)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        foreach (var (name, text) in files)
            File.WriteAllText(Path.Combine(directory, name), text, encoding);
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
