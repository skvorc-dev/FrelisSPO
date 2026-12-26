SELECT "Id" FROM "SfTask" WHERE (("Code" IS NOT NULL AND "Code" = @p0) OR ("Branch" IS DISTINCT FROM @p1)) ORDER BY "Id" ASC
