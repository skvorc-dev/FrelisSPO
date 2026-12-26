SELECT "Id" FROM "SfTask" WHERE ((NOT (("Active" IS NOT NULL AND "Active" = @p0) AND ("Rank" IS NOT NULL AND "Rank" = @p1))) OR (NOT ("Active" IS NOT NULL AND "Active" = @p2))) ORDER BY "Id" ASC
