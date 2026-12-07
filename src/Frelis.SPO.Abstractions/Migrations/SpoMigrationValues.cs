namespace Frelis.SPO.Abstractions.Migrations;

/// <summary>The constant types a migration may carry: defaults and SQL parameters.</summary>
internal static class SpoMigrationValues
{
    internal static void Check(object? value, string parameter)
    {
        if (value is null or bool or int or long or decimal or double or string or Guid or DateTime or DateTimeOffset or DateOnly or TimeOnly or byte[]
            or SpoMigrationDefaultPlaceholder)
            return;
        throw new ArgumentException("The value type is not supported in a migration.", parameter);
    }
}
