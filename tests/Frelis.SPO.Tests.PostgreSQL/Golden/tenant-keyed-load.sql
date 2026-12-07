SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = @p0 AND (("Id" = ANY(@p1))) ORDER BY "Id" ASC
