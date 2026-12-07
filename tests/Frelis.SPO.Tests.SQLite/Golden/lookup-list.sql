default-order: SELECT "Id", "Name" FROM "LkCustomer" WHERE ("IsDeleted" IS $p0) ORDER BY "Name" ASC NULLS FIRST, "Id" ASC NULLS FIRST
filtered-ordered: SELECT "Id", "Name" FROM "LkCustomer" WHERE (("Rank" > $p0) AND ("IsDeleted" IS $p1)) ORDER BY "Rank" DESC NULLS LAST, "Id" ASC NULLS FIRST
