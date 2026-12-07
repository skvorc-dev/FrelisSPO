namespace Frelis.SPO.Provider.SqlServer;

/// <summary>Why the SQL Server provider refused a server, a database, a connection or a model (<see cref="SpoSqlServerActivationException"/>).</summary>
/// <remarks>Experimental (D-64).</remarks>
public enum SpoSqlServerActivationKind
{
    /// <summary>The application's connection hook threw (<c>SPO1023</c>).</summary>
    ConnectionHook = 0,

    /// <summary>The server is older than SQL Server 2022 and is not Azure SQL Database or Azure SQL Managed Instance (<c>SPO1095</c>).</summary>
    ServerNotSupported = 1,

    /// <summary><c>READ_COMMITTED_SNAPSHOT</c> is off in the database (<c>SPO1096</c>).</summary>
    ReadCommittedSnapshotOff = 2,

    /// <summary>Snapshot isolation is not allowed in the database (<c>SPO1097</c>).</summary>
    SnapshotIsolationOff = 3,

    /// <summary>The database's compatibility level is below 160 (<c>SPO1098</c>).</summary>
    CompatibilityLevelTooLow = 4,

    /// <summary>A session option that filtered indexes depend on has the wrong setting on the connection (<c>SPO1099</c>).</summary>
    SessionOption = 5,

    /// <summary>The connection string turns on multiple active result sets (<c>SPO1100</c>).</summary>
    MultipleActiveResultSets = 6,

    /// <summary>The database's collation is not <c>Latin1_General_100_BIN2</c> (<c>SPO1101</c>).</summary>
    DatabaseCollation = 7,

    /// <summary>The database does not exist and may not be created here (<c>SPO1102</c>).</summary>
    DatabaseMissing = 8,

    /// <summary>A <c>decimal</c> column has no declared precision, or one above 28 (<c>SPO1103</c>).</summary>
    DecimalPrecision = 9,

    /// <summary>A primary key or a unique key is wider than SQL Server can index (<c>SPO1104</c>).</summary>
    IndexKeyTooLarge = 10,

    /// <summary>A member name of an enum stored as text is longer than the 128 characters its column takes (<c>SPO1106</c>).</summary>
    EnumNameTooLong = 11,

    /// <summary>An index of the model is on a text column without a length, which SQL Server cannot index (<c>SPO1122</c>).</summary>
    IndexColumnUnbounded = 12,
}
