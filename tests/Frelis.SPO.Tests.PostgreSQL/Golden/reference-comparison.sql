SELECT "Id", "Customer", "Region", "Rank", "Ledger" FROM "Order" WHERE ("Customer" IS NOT DISTINCT FROM @p0) ORDER BY "Id" ASC
