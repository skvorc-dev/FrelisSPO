SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = @p0 AND ("CompanyId" = ANY(@p1)) AND (("Id" = ANY(@p2))) ORDER BY "Id" ASC
