SELECT "Id", "Title", "Amount" FROM "Ledger" WHERE FALSE AND ((("Amount" > @p0) OR ("Title" IS NOT NULL AND "Title" = @p1))) ORDER BY "Id" ASC LIMIT @p2
