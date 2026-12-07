namespace Frelis.SPO.Abstractions.ObjectSpace;

/// <summary>Options for exporting a data subject's personal data (D-94, card P1.F17.3b; experimental, D-64).</summary>
public sealed class SpoSubjectExportOptions
{
    /// <summary>The default maximum number of rows an export may collect.</summary>
    public const int DefaultMaxRows = 100_000;

    /// <summary>The smallest allowed value for <see cref="MaxRows"/>.</summary>
    public const int MinMaxRows = 1;

    /// <summary>The largest allowed value for <see cref="MaxRows"/>.</summary>
    public const int MaxAllowedRows = 10_000_000;

    /// <summary>The default total content budget in bytes for files streamed by an export (256 MiB).</summary>
    public const long DefaultMaxFileBytes = 256L * 1024 * 1024;

    private int maxRows = DefaultMaxRows;
    private long maxFileBytes = DefaultMaxFileBytes;

    /// <summary>Includes the contents of readable files when the export writes to a destination stream.</summary>
    /// <remarks>Both forms include file metadata. A handle export with this option is refused.</remarks>
    public bool IncludeFiles { get; init; }

    /// <summary>Includes the subject's available read audit history, up to <see cref="MaxRows"/> entries.</summary>
    public bool IncludeReads { get; init; }

    /// <summary>The maximum total number of readable file bytes the stream form may export.</summary>
    /// <remarks>Defaults to <see cref="DefaultMaxFileBytes"/>. Zero allows only empty content.</remarks>
    public long MaxFileBytes
    {
        get => maxFileBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            maxFileBytes = value;
        }
    }

    /// <summary>
    /// The maximum number of rows (the subject's own row plus related rows) the export may collect before failing with
    /// <c>SPO1475</c>. Must be between <see cref="MinMaxRows"/> and <see cref="MaxAllowedRows"/>; defaults to <see cref="DefaultMaxRows"/>.
    /// </summary>
    public int MaxRows
    {
        get => maxRows;
        init
        {
            if (value is < MinMaxRows or > MaxAllowedRows)
                throw new ArgumentOutOfRangeException(nameof(value), value, $"MaxRows must be between {MinMaxRows} and {MaxAllowedRows}.");
            maxRows = value;
        }
    }
}
