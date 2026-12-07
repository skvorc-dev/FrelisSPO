SELECT "TenantId", "CompanyId", "Id", "Title", "Amount" FROM "Ledger" WHERE "TenantId" = $p0 AND "Id" = $p1 AND ("CompanyId" IN ($p2, $p3))
