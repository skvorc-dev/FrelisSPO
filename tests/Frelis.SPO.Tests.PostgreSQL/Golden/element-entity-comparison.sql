SELECT "Id", "Customer", "Region", "Rank", "Ledger" FROM "Order" WHERE ("Id" IS NOT NULL AND "Id" = @p0) ORDER BY "Id" ASC
