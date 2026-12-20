using Frelis.SPO.Abstractions.Resources;

namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>A migration script could not be generated for the reported steps.</summary>
public sealed class SpoMigrationScriptException : Exception
{
    /// <summary>The stable error code.</summary>
    public const string ErrorCode = "SPO1646";

    internal SpoMigrationScriptException(IReadOnlyList<string> steps)
        : base(AbstractionsMessages.MigrationScriptUnavailable(string.Join(", ", steps))) =>
        Steps = Array.AsReadOnly(steps.ToArray());

    /// <summary>The stable error code, <see cref="ErrorCode"/>.</summary>
    public string Code => ErrorCode;

    /// <summary>The registered names of all steps that cannot be scripted, in their execution order.</summary>
    public IReadOnlyList<string> Steps { get; }
}
