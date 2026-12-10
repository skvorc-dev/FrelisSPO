using Microsoft.Data.SqlClient;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Provider.SqlServer;
using Frelis.SPO.Provider.SqlServer.Data;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>A logged <c>Guid</c> is the model's value, not the arrangement SQL Server stores (card P1.F23.4). No server is needed.</summary>
public sealed class ShownGuidDialectTests
{
    private static readonly Guid Model = new("01a24274-57c5-7904-94a6-1a905c3ded39");
    private static readonly SchemaColumn Id = new("Id", SpoStorageType.Guid, IsNullable: false);
    private static readonly SqlServerDialect Dialect = new("dbo");
    private static readonly ValueRedaction Rule = new(Dialect);
    private static readonly ParameterField Field = new(new PropertyMetadata(1, "Id", typeof(Guid), isNullable: false), false);

    [Fact]
    public void AStoredGuidIsShownAsTheModelsGuid()
    {
        var stored = SqlServerValueConverter.ToStored(Id, Model, "t_plain");
        Assert.NotEqual(Model, stored);

        Assert.Equal([Model.ToString("D"), Model.ToString("D")], Shown(SpoTraceOperation.Query, new SqlServerBound(Id, stored, 0), SqlServerGuids.ToStored(Model)));
    }

    [Fact]
    public void ARawGuidIsRedactedUnlessLoggableAndThenIsTheModelsGuid()
    {
        using var lease = ValueMarks.Lease();
        // As the provider's renderer hands them over: the value with its column.
        var hidden = new SqlServerBound(Id, SqlServerValueConverter.ToStored(Id, Model, "raw"), 0, Rendered: true);
        var loggable = new SqlServerBound(Id, SqlServerValueConverter.ToStored(Id, Model, "raw"), 0, Rendered: true);

        Assert.Equal([ValueRedaction.Redacted, Model.ToString("D")], Shown(SpoTraceOperation.Raw, hidden, loggable));
    }

    [Fact]
    public void AGuidListSentAsOneTextShowsTheModelsGuids()
    {
        using var lease = ValueMarks.Lease();
        var other = Guid.CreateVersion7();
        var list = Dialect.KeyInJson(Id, [SqlServerGuids.ToStored(Model), SqlServerGuids.ToStored(other)]);

        Assert.NotNull(list);
        Assert.Equal([$"[{Model:D}, {other:D}]"], Shown(SpoTraceOperation.Query, list.Json));
    }

    private static string[] Shown(SpoTraceOperation operation, params object[] values)
    {
        using var lease = ValueMarks.Lease();
        using var command = new SqlCommand("SELECT 1 FROM [dbo].[t_plain]");
        for (var i = 0; i < values.Length; i++)
            command.Parameters.Add(SqlServerParameters.FromValue(SqlServerDialect.Marker(i), values[i]));
        ParameterField.Bind(command, operation == SpoTraceOperation.Raw
            ? [null, ParameterField.LoggableRaw] : Enumerable.Repeat<ParameterField?>(Field, values.Length).ToArray());
        return Rule.Describe(operation, command);
    }
}
