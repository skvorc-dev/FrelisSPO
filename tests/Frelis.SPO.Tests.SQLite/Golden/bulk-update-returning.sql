UPDATE "Invoice" SET "Title" = $p0, "Version" = ("Version" + $p1) WHERE ("Amount" > $p2) RETURNING "Id", "Version"
