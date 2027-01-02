using System.Collections.Frozen;
using System.ComponentModel;
using Microsoft.Data.SqlClient;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Provider.SqlServer.Resources;
using Frelis.SPO.Provider.SqlServer.Schema;
using Frelis.SPO.Provider.SqlServer.Sql;

namespace Frelis.SPO.Provider.SqlServer.Data;

/// <summary>
/// Maps SQL Server and Azure SQL error numbers to Frelis SPO's typed exceptions (D-62, D-86, D-120, card P1.F12.10).
/// Driver text is never copied into exception messages because it may quote values or identifiers outside the model.
/// </summary>
internal static class SqlServerErrorMap
{
    private const int UniqueConstraint = 2627;
    private const int UniqueIndex = 2601;
    private const int NullNotAllowed = 515;
    private const int ConstraintConflict = 547;
    private const int StringOrBinaryTruncated = 8152;
    private const int ColumnTruncated = 2628;
    private const int ArithmeticOverflow = 8115;
    private const int InvalidDateTime = 241;
    private const int DateTimeOutOfRange = 242;

    private static readonly FrozenSet<int> TransientNumbers = BuildTransientNumbers();

    private static FrozenSet<int> BuildTransientNumbers()
    {
        // Published SQL Server and Azure SQL Database / Managed Instance transient error numbers combined with
        // Microsoft.Data.SqlClient's own baseline transient list, excluding lock errors that have their own typed exceptions.
        // 596: the server ended the session while its statement ran.
        HashSet<int> numbers =
        [
            -2, -1, 20, 64, 233, 596, 997, 1204, 4060, 4221,
            10053, 10054, 10060, 10061, 10928, 10929, 10936, 11001,
            40143, 40197, 40501, 40540, 40544, 40549, 40550, 40551, 40552, 40553,
            40613, 40615, 40627, 42108, 42109, 49918, 49919, 49920,
        ];
        foreach (var number in SqlConfigurableRetryFactory.BaselineTransientErrors)
            if (number is not (1205 or 1222 or 3960 or 3961))
                numbers.Add(number);
        return numbers.ToFrozenSet();
    }

    // D-86: 1222 lock request time out (LOCK_TIMEOUT or NOWAIT), 1205 deadlock victim, 3960 and 3961 snapshot update conflict.
    internal static Exception? MapLockError(Exception exception)
    {
        if (exception is not SqlException sql)
            return null;
        foreach (SqlError error in sql.Errors)
        {
            if (MapLockError(error.Number, exception) is { } mapped)
                return mapped;
        }
        return null;
    }

    internal static Exception? MapLockError(int number, Exception exception) => number switch
    {
        1222 => new SpoLockTimeoutException(exception),
        1205 => new SpoDeadlockException(exception),
        3960 or 3961 => new SpoSerializationException(exception),
        _ => null,
    };

    // 8114 conversion of a parameter, 8115 arithmetic overflow, 8152 and 2628 a value that does not fit, 241 and 242 a date that cannot be
    // converted, 245 and 248 a value that cannot be converted, 220 and 232 an integer or float out of range, 8116 an argument type.
    internal static bool IsRowDataError(Exception exception)
    {
        if (exception is not SqlException sql)
            return false;
        foreach (SqlError error in sql.Errors)
            if (IsRowDataError(error.Number))
                return true;
        return false;
    }

    internal static bool IsRowDataError(int number) =>
        number is 8114 or ArithmeticOverflow or StringOrBinaryTruncated or ColumnTruncated or InvalidDateTime or DateTimeOutOfRange or 245 or 248 or 220 or 232 or 8116;

    internal static SpoConstraintViolationException? MapConstraintViolation(
        Exception exception, string? defaultTable = null, string? entity = null, IReadOnlyList<string>? primaryKey = null)
    {
        if (exception is not SqlException sql)
            return null;
        foreach (SqlError error in sql.Errors)
        {
            if (MapConstraintViolation(error.Number, error.Message, sql, defaultTable, entity, primaryKey) is { } mapped)
                return mapped;
        }
        return null;
    }

    internal static SpoConstraintViolationException? MapConstraintViolation(
        int number, string message, Exception inner, string? table, string? entity, IReadOnlyList<string>? primaryKey)
    {
        switch (number)
        {
            case UniqueConstraint or UniqueIndex:
            {
                var constraint = OwnConstraintName(message);
                var columns = constraint is not null && table is not null && primaryKey is { Count: > 0 }
                    && string.Equals(constraint, SqlServerDialect.ConstraintName("pk", table, []), StringComparison.Ordinal) ? primaryKey : null;
                return new SpoUniqueViolationException(innerException: inner, table: table, constraint: constraint, columns: columns, entity: entity);
            }
            case NullNotAllowed:
            {
                var column = QuotedNames(message).FirstOrDefault();
                return new SpoNotNullViolationException(innerException: inner, table: table, constraint: null, columns: column is null ? null : [column], entity: entity);
            }
            case ConstraintConflict:
            {
                var constraint = OwnConstraintName(message);
                // Frelis SPO names its foreign keys fk_; a conflict with any other constraint of this number is a check constraint.
                var isCheck = constraint is null && message.Contains("CHECK", StringComparison.Ordinal);
                return isCheck
                    ? new SpoCheckViolationException(innerException: inner, table: table, constraint: null, columns: null, entity: entity)
                    : new SpoForeignKeyViolationException(innerException: inner, table: table, constraint: constraint, columns: null, entity: entity);
            }
            default:
                return null;
        }
    }

    // Value errors can quote an input. Use only the error number to select a generic message, as for PostgreSQL SQLSTATEs.
    internal static SpoValueException? MapValueError(Exception exception, string? defaultTable = null)
    {
        if (exception is not SqlException sql)
            return null;
        foreach (SqlError error in sql.Errors)
        {
            if (MapValueError(error.Number, sql, defaultTable) is { } mapped)
                return mapped;
        }
        return null;
    }

    internal static SpoValueException? MapValueError(int number, Exception inner, string? table = null) => number switch
    {
        StringOrBinaryTruncated or ColumnTruncated => SpoValueException.ValueTooLong(table, innerException: inner),
        ArithmeticOverflow or InvalidDateTime or DateTimeOutOfRange => SpoValueException.ProviderValueOutOfRange(table, inner),
        _ => null,
    };

    // An arithmetic overflow in a read. With a SUM in the statement it is what LINQ's Sum throws, otherwise the value error of a write.
    // A null table means the statement is not a read of a query, and nothing is mapped.
    internal static Exception? QueryError(SqlException exception, string statement, string? table)
    {
        if (table is null || !exception.Errors.Cast<SqlError>().Any(static e => e.Number == ArithmeticOverflow))
            return null;
        return SqlRenderer.AddsUp(statement) ? new OverflowException(null, exception) : SpoValueException.ProviderValueOutOfRange(table, exception);
    }

    // Card P1.F12.16 (the phase of P1.F23.5): errors that are raised only while a connection is being made, so nothing of the request was
    // sent: 4060 the database cannot be opened, 40613 the database is not available at the moment, 40615 the firewall refused the client,
    // 10061 the connection was refused, 11001 the host was not found. Every other number may have arrived after a statement went out, so it
    // is AfterSend, the safe reading.
    private static readonly FrozenSet<int> BeforeSendNumbers = new[] { 4060, 10061, 11001, 40613, 40615 }.ToFrozenSet();

    // D-92, card P1.F12.13: the audit guard trigger refused an UPDATE or DELETE; the transaction is rolled back by then.
    internal static SpoObjectSpaceException? MapAuditGuard(Exception exception)
    {
        if (exception is not SqlException sql)
            return null;
        foreach (SqlError error in sql.Errors)
            if (MapAuditGuard(error.Number, exception) is { } mapped)
                return mapped;
        return null;
    }

    internal static SpoObjectSpaceException? MapAuditGuard(int number, Exception inner) =>
        number == SqlServerAuditGuard.ErrorNumber
            ? new SpoObjectSpaceException(SpoObjectSpaceException.AuditTableAppendOnly, SqlServerMessages.AuditTableAppendOnly, innerException: inner)
            : null;

    internal static SpoTransientException? MapTransientError(Exception exception)
    {
        if (exception is not SqlException sql)
            return null;
        // Lock errors keep their own typed exception even if a batch also mentions a retryable number.
        foreach (SqlError error in sql.Errors)
            if (MapLockError(error.Number, exception) is not null)
                return null;
        // Managed SqlClient can report a dropped established socket as SQL error zero with a TCP provider code: 2, or 0 when the server ended the session.
        // The server may already have processed the command, so the error is always AfterSend.
        if (sql.Errors.Cast<SqlError>().Any(static error => error.Number == 0 && error.Class == 20
            && (TcpProviderCodeIs(error.Message, " 2 - ") || TcpProviderCodeIs(error.Message, " 0 - "))))
            return new SpoTransientException(exception, SpoTransientPhase.AfterSend);
        return MapTransientError(sql.Errors.Cast<SqlError>().Select(static error => error.Number), exception);
    }

    // BeforeSend only when every retryable number of the answer says so.
    internal static SpoTransientException? MapTransientError(IEnumerable<int> numbers, Exception exception)
    {
        var transient = numbers.Where(IsTransientErrorNumber).ToList();
        if (transient.Count == 0)
            return null;
        return new SpoTransientException(exception,
            transient.TrueForAll(BeforeSendNumbers.Contains) ? SpoTransientPhase.BeforeSend : SpoTransientPhase.AfterSend);
    }

    internal static SpoTransientException? MapTransientError(int number, Exception exception) => MapTransientError([number], exception);

    // Card P1.F23.5c: a connection that could not be opened. Nothing of a request was sent, so the phase is BeforeSend. A login the server
    // refused (18456) and a database it cannot open (4060) are the application's to correct and stay the driver's error, as does every
    // other error with no transient number.
    internal static SpoTransientException? MapOpenError(Exception exception) =>
        exception is SqlException sql
            ? MapOpenError([.. sql.Errors.Cast<SqlError>().Select(static error => error.Number)], sql.Class, sql.InnerException, exception)
            : null;

    private const int CannotOpenDatabase = 4060;
    private const int LoginFailed = 18456;
    private const int Win32ConnectionRefused = 1225;
    private const int Win32WaitTimeout = 258;

    // Managed SNI can report a refused connection as number 0 with a SocketException. Native SNI can report Win32
    // connection refusal (1225) or wait timeout (258). The SQL engine also uses 1225 for an invalid application lock mode (severity 16).
    // On macOS the driver reports number 0 with a TimeoutException, or with no cause at all: then only its own error 40 tells a connection
    // that was never opened from a failed handshake or a refused certificate, which stay the driver's error.
    internal static SpoTransientException? MapOpenError(IReadOnlyList<int> numbers, byte severity, Exception? cause, Exception exception)
    {
        if (numbers.Any(static n => n is CannotOpenDatabase or LoginFailed))
            return null;
        var unreachable = numbers.Any(IsTransientErrorNumber)
            || (severity >= 20 && (numbers.Any(static n => n is Win32ConnectionRefused or Win32WaitTimeout)
                || (numbers.All(static n => n == 0)
                    && (cause is System.Net.Sockets.SocketException or TimeoutException
                        or Win32Exception { NativeErrorCode: Win32ConnectionRefused or Win32WaitTimeout }
                        || (cause is null && IsNoConnection(exception))))));
        return unreachable ? new SpoTransientException(exception, SpoTransientPhase.BeforeSend) : null;
    }

    private static bool IsNoConnection(Exception exception) => TcpProviderCodeIs(exception.Message, " 40 - ");

    // The words around the provider name and the number are localized, so only those two are read.
    private static bool TcpProviderCodeIs(string message, string code)
    {
        const string Provider = "TCP Provider, ";
        var start = message.LastIndexOf(Provider, StringComparison.Ordinal);
        return start >= 0 && message.AsSpan(start + Provider.Length).IndexOf(code, StringComparison.Ordinal) is var at and >= 0
            && message.AsSpan(start + Provider.Length, at).IndexOf(" - ", StringComparison.Ordinal) < 0;
    }

    internal static bool IsTransientErrorNumber(int number) => TransientNumbers.Contains(number);

    private static string? OwnConstraintName(string message) =>
        QuotedNames(message).FirstOrDefault(name => name.StartsWith("pk_", StringComparison.Ordinal) || name.StartsWith("ux_", StringComparison.Ordinal)
            || name.StartsWith("fk_", StringComparison.Ordinal));

    // The tokens between single or double quotes that are plain identifiers; a quoted value with any other character is skipped.
    private static IEnumerable<string> QuotedNames(string message)
    {
        for (var i = 0; i < message.Length; i++)
        {
            var quote = message[i];
            if (quote is not ('\'' or '"'))
                continue;
            var end = message.IndexOf(quote, i + 1);
            if (end < 0)
                yield break;
            var token = message[(i + 1)..end];
            if (token.Length is > 0 and <= SqlServerProvider.IdentifierLimit && token.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_'))
                yield return token;
            i = end;
        }
    }
}
