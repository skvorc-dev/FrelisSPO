SELECT "Id", "Email" FROM "Contact" WHERE "TenantId" = $p0 AND ((("Email__h" IS NOT NULL AND "Email__h" = $p1) OR ("Email__h" IS NOT NULL AND "Email__h" = $p2))) ORDER BY "Id" ASC NULLS FIRST
