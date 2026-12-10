using System.Data.Common;
using System.Globalization;

namespace Frelis.SPO.Tests.Conformance.SideBySide;

internal sealed record LegacyValues(int Count, long Total, bool Enabled, string Label, Guid Token, DateTime Stamp, decimal Amount, decimal Exact);
internal sealed record LegacyRow(LegacyValues Values, int Version, int? Kind);

/// <summary>Hand-written application SQL on its own native connection, with no reference to ObjectSpace or its SQL renderer.</summary>
internal sealed class LegacyClient(DbConnection connection, LegacySchema schema) : IDisposable
{
    internal DbCommand Command(string sql, params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
        return command;
    }

    internal int AddType(string name) =>
        Number("""INSERT INTO "SbType" ("Name") VALUES (@name) RETURNING "Id" """, ("name", name));

    internal int FindType(string name) =>
        Number("""SELECT "Id" FROM "SbType" WHERE "Name" = @name """, ("name", name));

    internal int Insert(LegacyValues value, int kind) => Number("""
        INSERT INTO "SbItem" ("Count", "Total", "Enabled", "Label", "Token", "Stamp", "Amount", "Exact", "Kind")
        VALUES (@count, @total, @enabled, @label, @token, @stamp, @amount, @exact, @kind) RETURNING "Id"
        """, [.. Parameters(value), ("kind", kind)]);

    internal LegacyRow? Read(int id)
    {
        using var command = Command("""
            SELECT "Count", "Total", "Enabled", "Label", "Token", "Stamp", "Amount", "Exact",
                   COALESCE("legacy_revision", 0), "Kind"
            FROM "SbItem" WHERE "Id" = @id AND "legacy_deleted" IS NULL
            """, ("id", id));
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;

        var token = reader.GetValue(4) switch
        {
            Guid value => value,
            byte[] bytes => new Guid(bytes, bigEndian: true),
            string value => Guid.Parse(value),
            _ => throw new InvalidOperationException("Unexpected legacy token type."),
        };
        var stamp = reader.GetValue(5) switch
        {
            DateTime value => DateTime.SpecifyKind(value, DateTimeKind.Utc),
            long ticks => new DateTime(ticks, DateTimeKind.Utc),
            string value => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
            _ => throw new InvalidOperationException("Unexpected legacy timestamp type."),
        };
        var amount = Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture);
        var values = new LegacyValues(
            Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture), Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
            Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture), reader.GetString(3).TrimEnd(' '), token, stamp,
            schema.Amount == "INTEGER" ? amount / 100 : amount, Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture));
        return new(values, Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
            reader.IsDBNull(9) ? null : Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture));
    }

    internal bool Update(int id, int version, string label) =>
        Execute("""
            UPDATE "SbItem" SET "Label" = @label, "legacy_revision" = COALESCE("legacy_revision", 0) + 1
            WHERE "Id" = @id AND "legacy_deleted" IS NULL AND COALESCE("legacy_revision", 0) = @version
            """, ("id", id), ("version", version), ("label", label)) == 1;

    internal bool Delete(int id, int version) =>
        Execute("""
            UPDATE "SbItem" SET "legacy_deleted" = 1, "legacy_revision" = COALESCE("legacy_revision", 0) + 1
            WHERE "Id" = @id AND "legacy_deleted" IS NULL AND COALESCE("legacy_revision", 0) = @version
            """, ("id", id), ("version", version)) == 1;

    internal bool Restore(int id, int version) =>
        Execute("""
            UPDATE "SbItem" SET "legacy_deleted" = NULL, "legacy_revision" = COALESCE("legacy_revision", 0) + 1
            WHERE "Id" = @id AND "legacy_deleted" IS NOT NULL AND COALESCE("legacy_revision", 0) = @version
            """, ("id", id), ("version", version)) == 1;

    internal int Link(int source, int target) => Number("""
        INSERT INTO "SbLink" ("Source", "Target") VALUES (@source, @target) RETURNING "Id"
        """, ("source", source), ("target", target));

    internal (int Source, int Target)? ReadLink(int id)
    {
        using var command = Command("""
            SELECT "Source", "Target" FROM "SbLink" WHERE "Id" = @id AND "legacy_deleted" IS NULL
            """, ("id", id));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture), Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture))
            : null;
    }

    internal int Execute(string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteNonQuery();
    }

    private int Number(string sql, params (string Name, object? Value)[] values)
    {
        using var command = Command(sql, values);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private (string Name, object? Value)[] Parameters(LegacyValues value) =>
    [
        ("count", value.Count), ("total", value.Total),
        ("enabled", schema.Enabled == "boolean" ? value.Enabled : value.Enabled ? 1 : 0),
        ("label", value.Label),
        ("token", schema.Token switch { "uuid" => value.Token, "BLOB" => value.Token.ToByteArray(bigEndian: true), _ => value.Token.ToString("D") }),
        ("stamp", schema.Stamp switch
        {
            "INTEGER" => value.Stamp.Ticks,
            "TEXT" => value.Stamp.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
            "timestamp without time zone" => DateTime.SpecifyKind(value.Stamp, DateTimeKind.Unspecified),
            _ => value.Stamp,
        }),
        ("amount", schema.Amount switch
        {
            "INTEGER" => decimal.ToInt64(value.Amount * 100),
            "TEXT" => value.Amount.ToString(CultureInfo.InvariantCulture),
            _ => value.Amount,
        }),
        ("exact", schema.IsSqlite ? value.Exact.ToString(CultureInfo.InvariantCulture) : value.Exact),
    ];

    public void Dispose() => connection.Dispose();
}
