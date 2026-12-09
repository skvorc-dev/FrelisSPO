namespace Frelis.SPO.Abstractions.Schema;

// Catalog types selected by the built-in providers. These are never used to generate DDL.
internal enum ExistingColumnKind
{
    SqliteInteger,
    SqliteText,
    SqliteUtcText,
    SqliteDecimalText,
    SqliteScaledDecimal,
    Int16,
    Int32,
    Int64,
    Byte,
    Text,
    BoundedText,
    FixedText,
    Decimal,
    Timestamp,
    DateTime,
    DateTimeOffset,
}

internal readonly record struct ExistingColumnStorage(ExistingColumnKind Kind, int? Size = null, int? Scale = null);
