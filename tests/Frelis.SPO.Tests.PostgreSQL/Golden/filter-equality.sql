SELECT "Id" FROM "SfTask" WHERE (("Title" IS NOT NULL AND "Title" = @p0) OR ("Note" IS DISTINCT FROM @p1)) ORDER BY "Id" ASC
