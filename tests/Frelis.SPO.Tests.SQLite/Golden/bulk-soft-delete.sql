UPDATE "Invoice" SET "IsDeleted" = $p0, "DeletedAt" = $p1, "Version" = ("Version" + $p2) WHERE ("IsDeleted" IS $p3)
