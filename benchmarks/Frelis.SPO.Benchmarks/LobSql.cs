using Dapper;

namespace Frelis.SPO.Benchmarks;

/// <summary>
/// The SQL the Dapper and hand-written ADO.NET sides of the line-of-business scenarios run on SQLite (card P1.F6.1): the table names, the
/// restriction each mode puts on every read and write (the same one FrankenSPO and the EF Core mirror apply), and the parameters.
/// Every value is a parameter; the text holds only constants.
/// </summary>
internal sealed class LobSql
{
    // The restriction of a mode, as the tail of a WHERE clause that already has a condition (so it starts with AND).
    private LobSql(string items, string owners, string children, string itemScope, string ownerScope, string childScope, string scopeColumn, string scopeParameter)
    {
        // The columns FrankenSPO reads of each table, the mode's scope column (CompanyId, TenantId) among them. The withheld SecuredItem.Secret is read by no side.
        ItemColumns = "Id, CreatedAt, ModifiedAt, CreatedBy, ModifiedBy, Name, Description, Value" + scopeColumn;
        OwnerColumns = "Id, CreatedAt, ModifiedAt, CreatedBy, ModifiedBy, Name" + scopeColumn;
        ChildColumns = "Id, CreatedAt, ModifiedAt, CreatedBy, ModifiedBy, Name, Value, Owner" + scopeColumn;
        Items = items;
        Owners = owners;
        Children = children;
        ItemScope = itemScope;
        OwnerScope = ownerScope;
        ChildScope = childScope;
        ScopeColumn = scopeColumn;
        ScopeParameter = scopeParameter;
    }

    public string Items { get; }

    public string Owners { get; }

    public string Children { get; }

    public string ItemScope { get; }

    public string OwnerScope { get; }

    public string ChildScope { get; }

    /// <summary>The mode's scope column as a further column of a list (<c>, CompanyId</c> or <c>, TenantId</c>); empty in plain mode.</summary>
    public string ScopeColumn { get; }

    /// <summary>Its parameter in the VALUES list (<c>, @s</c>); empty in plain mode.</summary>
    public string ScopeParameter { get; }

    /// <summary>The columns of a read of an item.</summary>
    public string ItemColumns { get; }

    /// <summary>The columns of a read of an owner.</summary>
    public string OwnerColumns { get; }

    /// <summary>The columns of a read of a child.</summary>
    public string ChildColumns { get; }

    public static LobSql For(LobMode mode) => mode switch
    {
        LobMode.Plain => new("benchmark_items", "plain_owners", "plain_children", "", "", "", "", ""),
        LobMode.Company => new("company_items", "company_owners", "company_children",
            " AND CompanyId IN (@c0, @c1, @c2)", " AND CompanyId IN (@c0, @c1, @c2)", " AND CompanyId IN (@c0, @c1, @c2)", ", CompanyId", ", @s"),
        _ => new("secured_items", "secured_owners", "secured_children",
            " AND TenantId = @t AND Value >= " + LobEnvironment.SecuredFloor, " AND TenantId = @t", " AND TenantId = @t AND Value >= 0", ", TenantId", ", @s"),
    };

    /// <summary>The parameters every mode's scope needs: the tenant, the three active companies, and the scope value an insert stamps.</summary>
    public static DynamicParameters Scope(LobMode mode)
    {
        var parameters = new DynamicParameters();
        parameters.Add("t", LobEnvironment.Tenant.ToString("D"));
        parameters.Add("c0", LobEnvironment.Companies[0].ToString("D"));
        parameters.Add("c1", LobEnvironment.Companies[1].ToString("D"));
        parameters.Add("c2", LobEnvironment.Companies[2].ToString("D"));
        parameters.Add("s", mode == LobMode.Company ? LobEnvironment.Companies[0].ToString("D") : LobEnvironment.Tenant.ToString("D"));
        return parameters;
    }
}

/// <summary>A row of an owner table for Dapper.</summary>
public sealed class LobOwnerRow
{
    public string Id { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public string Name { get; set; } = "";
    public string? CompanyId { get; set; }
    public string? TenantId { get; set; }
}

/// <summary>A row of a child table for Dapper.</summary>
public sealed class LobChildRow
{
    public string Id { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime ModifiedAt { get; set; }
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public string Name { get; set; } = "";
    public int Value { get; set; }
    public string Owner { get; set; } = "";
    public string? CompanyId { get; set; }
    public string? TenantId { get; set; }
}
