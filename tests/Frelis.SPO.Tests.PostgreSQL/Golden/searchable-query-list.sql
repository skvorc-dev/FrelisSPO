SELECT "Id", "Email" FROM "Contact" WHERE "TenantId" = @p0 AND ((("Email__h" IS NOT DISTINCT FROM @p1) OR ("Email__h" IS NOT DISTINCT FROM @p2))) ORDER BY "Id" ASC
