SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = $p0 AND ("CompanyId" IN ($p1, $p2)) AND (("Id" IN ($p3, $p4, $p5, $p6))) ORDER BY "Id" ASC NULLS FIRST
