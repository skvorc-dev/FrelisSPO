default-order: SELECT "Id", "Name" FROM "LkCustomer" WHERE ("IsDeleted" IS NOT DISTINCT FROM @p0) ORDER BY "Name" COLLATE "C" ASC, "Id" ASC
filtered-ordered: SELECT "Id", "Name" FROM "LkCustomer" WHERE (("Rank" > @p0) AND ("IsDeleted" IS NOT DISTINCT FROM @p1)) ORDER BY "Rank" DESC, "Id" ASC
