using Frelis.SPO.Abstractions.Exceptions;
using Frelis.SPO.Provider.SqlServer.Sql;
using Xunit;

namespace Frelis.SPO.Tests.SqlServer;

/// <summary>The map from SQL Server's constraint errors to the typed violations (card P1.F12.7, D-62); it needs no server.</summary>
public sealed class SqlServerConstraintMapTests
{
    private static readonly Exception Inner = new InvalidOperationException("driver");

    private static SpoConstraintViolationException? Map(int number, string message, string? table = "Customer", IReadOnlyList<string>? key = null) =>
        SqlServerDialect.MapConstraintViolation(number, message, Inner, table, "App.Customer", key ?? ["Id"]);

    [Fact]
    public void ADuplicatePrimaryKeyIsAUniqueViolationWithTheKeyColumnsAndNeverTheValue()
    {
        var ex = Assert.IsType<SpoUniqueViolationException>(Map(2627,
            "Violation of PRIMARY KEY constraint 'pk_Customer'. Cannot insert duplicate key in object 'dbo.Customer'. The duplicate key value is (secret-value)."));

        Assert.Equal(("Customer", "pk_Customer"), (ex.Table, ex.Constraint));
        Assert.Equal(["Id"], ex.Columns);
        Assert.DoesNotContain("secret-value", ex.Message, StringComparison.Ordinal);
        Assert.Same(Inner, ex.InnerException);
    }

    [Fact]
    public void ADuplicateInAUniqueIndexNamesTheIndexAndNoColumns()
    {
        var ex = Assert.IsType<SpoUniqueViolationException>(Map(2601,
            "Cannot insert duplicate key row in object 'dbo.Customer' with unique index 'ux_Customer_Code'. The duplicate key value is (C-1)."));

        Assert.Equal("ux_Customer_Code", ex.Constraint);
        Assert.Empty(ex.Columns);
    }

    [Fact]
    public void AValueThatLooksLikeAConstraintNameIsNotTakenBeforeTheRealOne()
    {
        var ex = Assert.IsType<SpoUniqueViolationException>(Map(2627,
            "Violation of UNIQUE KEY constraint 'ux_Customer_Code'. Cannot insert duplicate key in object 'dbo.Customer'. The duplicate key value is ('pk_fake', it's)."));

        Assert.Equal("ux_Customer_Code", ex.Constraint);
        Assert.DoesNotContain("pk_fake", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ANullInARequiredColumnNamesTheColumn()
    {
        var ex = Assert.IsType<SpoNotNullViolationException>(Map(515,
            "Cannot insert the value NULL into column 'Name', table 'app.dbo.Customer'; column does not allow nulls. INSERT fails."));

        Assert.Equal(["Name"], ex.Columns);
        Assert.Equal("Customer", ex.Table);
    }

    [Fact]
    public void AConflictWithAForeignKeyAndWithACheckConstraintAreToldApart()
    {
        var foreignKey = Assert.IsType<SpoForeignKeyViolationException>(Map(547,
            "The INSERT statement conflicted with the FOREIGN KEY constraint \"fk_Order_CustomerId\". The conflict occurred in database \"app\", table \"dbo.Customer\", column 'Id'."));
        Assert.Equal("fk_Order_CustomerId", foreignKey.Constraint);

        Assert.IsType<SpoForeignKeyViolationException>(Map(547,
            "The DELETE statement conflicted with the REFERENCE constraint \"fk_Order_CustomerId\". The conflict occurred in database \"app\", table \"dbo.Order\", column 'CustomerId'."));
        Assert.IsType<SpoCheckViolationException>(Map(547,
            "The INSERT statement conflicted with the CHECK constraint \"ck_amount\". The conflict occurred in database \"app\", table \"dbo.Order\", column 'Amount'."));
    }

    [Fact]
    public void AnyOtherErrorIsNotAConstraintViolation()
    {
        Assert.Null(Map(8115, "Arithmetic overflow error converting expression to data type int."));
        Assert.Null(Map(1205, "Transaction was deadlocked."));
        Assert.Null(new SqlServerDialect("dbo").MapConstraintViolation(new InvalidOperationException("not a driver error")));
    }
}
