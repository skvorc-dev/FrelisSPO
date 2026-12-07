SELECT "TenantId", "CompanyId", "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = @p0 AND "Id" = @p1 AND ("CompanyId" = ANY(@p2))
