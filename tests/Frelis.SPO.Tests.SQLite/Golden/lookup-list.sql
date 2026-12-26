default-order: SELECT "Id", "Name" FROM "LkCustomer" WHERE ("IsDeleted" = 0) ORDER BY "Name" ASC NULLS FIRST, "Id" ASC NULLS FIRST
filtered-ordered: SELECT "Id", "Name" FROM "LkCustomer" WHERE (("Rank" > $p0) AND ("IsDeleted" = 0)) ORDER BY "Rank" DESC NULLS LAST, "Id" ASC NULLS FIRST
