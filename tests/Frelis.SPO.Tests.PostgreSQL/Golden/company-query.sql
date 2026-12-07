SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = @p0 AND ("CompanyId" = ANY(@p1)) AND ((("Amount" > @p2) OR ("Title" IS NOT DISTINCT FROM @p3))) ORDER BY "Id" ASC LIMIT @p4
