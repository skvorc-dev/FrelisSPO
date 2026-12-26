SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = @p0 AND ((("Amount" > @p1) OR ("Title" IS NOT NULL AND "Title" = @p2))) ORDER BY "Id" ASC LIMIT @p3
