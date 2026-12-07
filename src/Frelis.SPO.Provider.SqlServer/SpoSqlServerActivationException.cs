namespace Frelis.SPO.Provider.SqlServer;

/// <summary>
/// The SQL Server provider refused to work with a server, a database, a connection or a model, before it ran any statement of its
/// own on the data (fail closed). The message names what is wrong and how to fix it.
/// </summary>
/// <remarks>
/// Experimental (D-64). The message never carries the driver's error text or a value. Only <see cref="SpoSqlServerActivationKind.ConnectionHook"/>
/// has an inner exception: the one the application's hook threw.
/// </remarks>
public sealed class SpoSqlServerActivationException : Exception
{
    /// <summary>The code of <see cref="SpoSqlServerActivationKind.ConnectionHook"/>, shared with the other providers' connection hooks.</summary>
    public const string ConnectionHookCode = "SPO1023";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.ServerNotSupported"/>.</summary>
    public const string ServerNotSupportedCode = "SPO1095";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.ReadCommittedSnapshotOff"/>.</summary>
    public const string ReadCommittedSnapshotOffCode = "SPO1096";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.SnapshotIsolationOff"/>.</summary>
    public const string SnapshotIsolationOffCode = "SPO1097";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.CompatibilityLevelTooLow"/>.</summary>
    public const string CompatibilityLevelTooLowCode = "SPO1098";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.SessionOption"/>.</summary>
    public const string SessionOptionCode = "SPO1099";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.MultipleActiveResultSets"/>.</summary>
    public const string MultipleActiveResultSetsCode = "SPO1100";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.DatabaseCollation"/>.</summary>
    public const string DatabaseCollationCode = "SPO1101";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.DatabaseMissing"/>.</summary>
    public const string DatabaseMissingCode = "SPO1102";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.DecimalPrecision"/>.</summary>
    public const string DecimalPrecisionCode = "SPO1103";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.IndexKeyTooLarge"/>.</summary>
    public const string IndexKeyTooLargeCode = "SPO1104";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.EnumNameTooLong"/>.</summary>
    public const string EnumNameTooLongCode = "SPO1106";

    /// <summary>The code of <see cref="SpoSqlServerActivationKind.IndexColumnUnbounded"/>.</summary>
    public const string IndexColumnUnboundedCode = "SPO1122";

    internal SpoSqlServerActivationException(SpoSqlServerActivationKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    /// <summary>What was refused.</summary>
    public SpoSqlServerActivationKind Kind { get; }

    /// <summary>The stable error code of <see cref="Kind"/>.</summary>
    public string Code => Kind switch
    {
        SpoSqlServerActivationKind.ConnectionHook => ConnectionHookCode,
        SpoSqlServerActivationKind.ServerNotSupported => ServerNotSupportedCode,
        SpoSqlServerActivationKind.ReadCommittedSnapshotOff => ReadCommittedSnapshotOffCode,
        SpoSqlServerActivationKind.SnapshotIsolationOff => SnapshotIsolationOffCode,
        SpoSqlServerActivationKind.CompatibilityLevelTooLow => CompatibilityLevelTooLowCode,
        SpoSqlServerActivationKind.SessionOption => SessionOptionCode,
        SpoSqlServerActivationKind.MultipleActiveResultSets => MultipleActiveResultSetsCode,
        SpoSqlServerActivationKind.DatabaseCollation => DatabaseCollationCode,
        SpoSqlServerActivationKind.DatabaseMissing => DatabaseMissingCode,
        SpoSqlServerActivationKind.DecimalPrecision => DecimalPrecisionCode,
        SpoSqlServerActivationKind.IndexKeyTooLarge => IndexKeyTooLargeCode,
        SpoSqlServerActivationKind.IndexColumnUnbounded => IndexColumnUnboundedCode,
        _ => EnumNameTooLongCode,
    };
}
