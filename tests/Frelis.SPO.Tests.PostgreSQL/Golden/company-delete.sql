DELETE FROM "Ledger" WHERE "TenantId" = @p0 AND "Id" = @p1 AND ("CompanyId" = ANY(@p2))
