SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = $p0 AND ((("Amount" > $p1) OR ("Title" IS $p2))) ORDER BY "Id" ASC NULLS FIRST LIMIT $p3
