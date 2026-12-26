UPDATE "Invoice" SET "IsDeleted" = @p0, "DeletedAt" = @p1 WHERE ("IsDeleted" IS NOT NULL AND "IsDeleted" = @p2) RETURNING "Id"
