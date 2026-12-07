using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Updates;

/// <summary>Thrown when an update script or seeder fails, or the update refuses to run them (D-187).</summary>
/// <remarks>
/// The message names the module and the script id, never a data value or SQL text. The script's own exception, if any, is the
/// <see cref="Exception.InnerException"/>; it is the application's and may quote data, so log it only where data may be logged.
/// Experimental (D-64).
/// </remarks>
public sealed class SpoUpdateException : Exception
{
    /// <summary>A script failed.</summary>
    public const string ScriptFailedCode = "SPO1360";

    /// <summary>A seeder failed.</summary>
    public const string SeederFailedCode = "SPO1361";

    /// <summary>A module declares an invalid script.</summary>
    public const string InvalidScriptCode = "SPO1362";

    /// <summary>No scope source for a model in tenant or company mode.</summary>
    public const string ScopeSourceMissingCode = "SPO1363";

    /// <summary>Scripts are pending and the schema mode does not run them.</summary>
    public const string PendingCode = "SPO1364";

    /// <summary>The provider cannot run scripts with a record.</summary>
    public const string ProviderNotSupportedCode = "SPO1365";

    /// <summary>The scope source returned an unfit unit.</summary>
    public const string InvalidUnitCode = "SPO1366";

    internal SpoUpdateException(SpoUpdateErrorKind kind, string module, string? scriptId = null, SpoUpdatePhase? phase = null, Exception? innerException = null)
        : base(AbstractionsMessages.UpdateError(kind, module, scriptId ?? string.Empty, phase?.ToString() ?? string.Empty), innerException)
    {
        Kind = kind;
        Code = kind switch
        {
            SpoUpdateErrorKind.ScriptFailed => ScriptFailedCode,
            SpoUpdateErrorKind.SeederFailed => SeederFailedCode,
            SpoUpdateErrorKind.InvalidScript => InvalidScriptCode,
            SpoUpdateErrorKind.ScopeSourceMissing => ScopeSourceMissingCode,
            SpoUpdateErrorKind.Pending => PendingCode,
            SpoUpdateErrorKind.ProviderNotSupported => ProviderNotSupportedCode,
            _ => InvalidUnitCode,
        };
        Module = module;
        ScriptId = scriptId;
        Phase = phase;
    }

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }

    /// <summary>What went wrong.</summary>
    public SpoUpdateErrorKind Kind { get; }

    /// <summary>The module's stream id.</summary>
    public string Module { get; }

    /// <summary>The script id or seeder name, or null when the error is about the module.</summary>
    public string? ScriptId { get; }

    /// <summary>The phase of the script, or null.</summary>
    public SpoUpdatePhase? Phase { get; }
}
