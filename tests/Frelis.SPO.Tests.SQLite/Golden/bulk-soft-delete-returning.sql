UPDATE "Invoice" SET "IsDeleted" = $p0, "DeletedAt" = $p1 WHERE ("IsDeleted" IS $p2) RETURNING "Id"
