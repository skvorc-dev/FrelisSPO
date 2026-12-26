SELECT "Id", "Email" FROM "Contact" WHERE "TenantId" = $p0 AND (("Email__h" IS NOT NULL AND "Email__h" = $p1)) ORDER BY "Id" ASC NULLS FIRST LIMIT $p2
