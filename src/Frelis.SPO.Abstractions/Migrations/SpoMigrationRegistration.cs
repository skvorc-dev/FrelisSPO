namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>One migration with the facts of its <see cref="SpoMigrationAttribute"/>, as the generator emits it.</summary>
/// <remarks>Registered with <c>SpoModelBuilder.UseMigrations</c>. Core reads these values instead of reflecting over attributes.</remarks>
public sealed class SpoMigrationRegistration
{
    /// <summary>Creates the registration.</summary>
    /// <param name="stream">The stream ID.</param>
    /// <param name="version">The positive version within the stream.</param>
    /// <param name="name">The migration's name.</param>
    /// <param name="migration">The migration.</param>
    /// <param name="after">A <c>stream:version</c> dependency, or null.</param>
    /// <param name="allowDataLoss">Whether the migration may drop tables and columns.</param>
    /// <exception cref="ArgumentException">A value is empty, the version is not positive, or <paramref name="after"/> is not <c>stream:version</c>.</exception>
    public SpoMigrationRegistration(string stream, long version, string name, SpoMigration migration, string? after = null, bool allowDataLoss = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(migration);
        Stream = stream;
        Version = version;
        Name = name;
        Migration = migration;
        AllowDataLoss = allowDataLoss;
        if (after is not null)
        {
            var colon = after.LastIndexOf(':');
            if (colon <= 0 || !long.TryParse(after.AsSpan(colon + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var afterVersion) || afterVersion <= 0)
                throw new ArgumentException("A dependency is written stream:version with a positive version.", nameof(after));
            After = after;
            AfterStream = after[..colon];
            AfterVersion = afterVersion;
        }
    }

    /// <summary>The stream ID.</summary>
    public string Stream { get; }

    /// <summary>The version within the stream.</summary>
    public long Version { get; }

    /// <summary>The migration's name.</summary>
    public string Name { get; }

    /// <summary>The migration.</summary>
    public SpoMigration Migration { get; }

    /// <summary>Whether the migration may drop tables and columns.</summary>
    public bool AllowDataLoss { get; }

    /// <summary>The dependency as written, <c>stream:version</c>, or null.</summary>
    public string? After { get; }

    /// <summary>The stream of the dependency, or null.</summary>
    public string? AfterStream { get; }

    /// <summary>The version of the dependency, or null.</summary>
    public long? AfterVersion { get; }
}
