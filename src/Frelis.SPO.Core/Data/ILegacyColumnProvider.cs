namespace Frelis.SPO.Core.Data;

/// <summary>A provider that reads and writes the legacy forms of system columns (D-135, step F20).</summary>
/// <remarks>A model with such a column on a provider without this fails at activation (SPO1502), never a silently different column.</remarks>
internal interface ILegacyColumnProvider;
