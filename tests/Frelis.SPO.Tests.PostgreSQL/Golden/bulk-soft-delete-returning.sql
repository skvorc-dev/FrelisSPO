UPDATE "Invoice" SET "IsDeleted" = @p0, "DeletedAt" = @p1 WHERE ("IsDeleted" IS NOT DISTINCT FROM @p2) RETURNING "Id"
