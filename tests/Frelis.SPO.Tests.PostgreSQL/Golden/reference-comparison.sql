SELECT "Id", "Customer", "Region", "Rank", "Ledger" FROM "Order" WHERE ("Customer" IS NOT NULL AND "Customer" = @p0) ORDER BY "Id" ASC
