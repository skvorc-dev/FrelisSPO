default-order: SELECT "Id", "Name" FROM "LkCustomer" WHERE ("IsDeleted" = FALSE) ORDER BY "Name" COLLATE "C" ASC, "Id" ASC
filtered-ordered: SELECT "Id", "Name" FROM "LkCustomer" WHERE (("Rank" > @p0) AND ("IsDeleted" = FALSE)) ORDER BY "Rank" DESC, "Id" ASC
