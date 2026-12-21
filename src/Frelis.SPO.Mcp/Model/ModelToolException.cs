namespace Frelis.SPO.Mcp.Model;

internal sealed class ModelToolException(string message, string? code = null) : Exception(message)
{
    internal string? Code { get; } = code;
}
