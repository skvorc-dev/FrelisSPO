SELECT "Id", "Customer", "Region", "Rank", "Ledger" FROM "Order" WHERE ("Region" IS NULL) ORDER BY "Id" ASC NULLS FIRST
