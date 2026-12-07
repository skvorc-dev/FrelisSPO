namespace Frelis.SPO.Abstractions.Query;

/// <summary>A value of a raw SQL statement that diagnostics may show, made by <see cref="SpoSql.Loggable"/> (card P1.F23.4, D-190).</summary>
/// <remarks>Experimental (D-64). It changes nothing about how the value is sent: it is a parameter as any other.</remarks>
public sealed class SpoLoggableValue
{
    internal SpoLoggableValue(object? value) => Value = value;

    internal object? Value { get; }

    /// <summary>The name of the type; never the value.</summary>
    public override string ToString() => nameof(SpoLoggableValue);
}
