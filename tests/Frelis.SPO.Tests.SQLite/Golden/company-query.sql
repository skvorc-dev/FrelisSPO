SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = $p0 AND ("CompanyId" IN ($p1, $p2)) AND ((("Amount" > $p3) OR ("Title" IS $p4))) ORDER BY "Id" ASC NULLS FIRST LIMIT $p5
